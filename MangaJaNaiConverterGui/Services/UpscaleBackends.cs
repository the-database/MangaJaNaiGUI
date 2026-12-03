using MangaJaNaiConverterGui.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MangaJaNaiConverterGui.Services
{
    // What the CUDA backend has on this install: TensorRT (the trt-runtime component), TensorRT-RTX
    // (its component, Windows only) and libaji's built-in CUDA kernels (aji_cuda beside libaji).
    public sealed record CudaRuntime(bool TensorRt, bool TensorRtRtx, bool Native)
    {
        // Whether CUDA has engines on a GPU of compute capability cc ("8.6") with this engine
        // fallback, as mangajanai_upscale picks them: the TensorRT fallback runs TensorRT only; the
        // TensorRT-RTX one runs TensorRT-RTX and falls back to TensorRT; Auto (and Linux, which has
        // only TensorRT) takes TensorRT-RTX where it's the default (GpuSupport.TensorRtRtxDefault),
        // else TensorRT.
        public bool EnginesFor(string? fallback, string? cc, bool windows) =>
            UpscaleBackends.NormalizeFallback(fallback, windows) switch
            {
                UpscaleBackends.TensorRt => TensorRt,
                UpscaleBackends.TensorRtRtx => TensorRtRtx || TensorRt,
                _ => TensorRt || (windows && TensorRtRtx && GpuSupport.TensorRtRtxDefault(cc)),
            };

        public CudaState StateOf(string? fallback, string? cc, bool windows) =>
            GpuSupport.CudaStateOf(cc, EnginesFor(fallback, cc, windows), Native);
    }

    // The App Settings backend choices (the saved UpscaleBackend strings: Auto, CUDA, DirectML), the
    // engine fallback under CUDA (the saved CudaFallback: Auto, TensorRT, TensorRT-RTX), and what each
    // asks of mangajanai_upscale. A saved backend this version doesn't know counts as Auto; the
    // backends saved before CUDA (TensorRT, TensorRT-RTX) read as CUDA with that engine fallback.
    public static class UpscaleBackends
    {
        public const string Auto = "Auto";
        // The NVIDIA backend: libaji's built-in CUDA kernels for the models they run (RTX 30 series
        // and newer), TensorRT-RTX or TensorRT engines for the rest.
        public const string Cuda = "CUDA";
        public const string DirectMl = "DirectML";
        // CUDA's engine fallbacks, and the names the NVIDIA backends were saved under before CUDA.
        public const string TensorRt = "TensorRT";
        public const string TensorRtRtx = "TensorRT-RTX";

        // AJI_NATIVE for the backend process: native kernels are libaji's default, so only "off" is
        // set, and with them on an AJI_NATIVE the user set themselves is left alone.
        public static void ApplyNativeKernels(IDictionary<string, string?> environment, bool useNative)
        {
            if (!useNative)
            {
                environment["AJI_NATIVE"] = "off";
            }
        }

        // mangajanai_upscale's --backend names (MangaJaNaiCLI 0.10.0: cuda; tensorrt and tensorrt-rtx
        // are CUDA with only those engines).
        public const string CliAuto = "auto";
        public const string CliCuda = "cuda";
        public const string CliTensorRt = "tensorrt";
        public const string CliTensorRtRtx = "tensorrt-rtx";
        public const string CliDirectMl = "directml";

        // DirectML and TensorRT-RTX run on Windows only (libaji builds neither for Linux), so on Linux
        // CUDA (with TensorRT engines) is the one backend and Auto means CUDA. The App Settings
        // choices follow these.
        public static bool DirectMlAvailable => OperatingSystem.IsWindows();
        public static bool TensorRtRtxAvailable => OperatingSystem.IsWindows();
        public static bool CudaOnly => !DirectMlAvailable;

        static bool Is(string? value, string name) => string.Equals(value?.Trim(), name, StringComparison.OrdinalIgnoreCase);

        public static string Normalize(string? choice) => Normalize(choice, OperatingSystem.IsWindows());

        // windows: whether DirectML exists here; a choice that doesn't counts as Auto. CUDA under any
        // of its names (cuda, cuda-native, and TensorRT / TensorRT-RTX, saved before CUDA), any case.
        public static string Normalize(string? choice, bool windows) =>
            Is(choice, Cuda) || Is(choice, "cuda-native") || Is(choice, TensorRt) || Is(choice, TensorRtRtx) ? Cuda
            : windows && Is(choice, DirectMl) ? DirectMl
            : Auto;

        public static string NormalizeFallback(string? fallback) => NormalizeFallback(fallback, OperatingSystem.IsWindows());

        // TensorRT-RTX exists on Windows only; elsewhere, and for anything else, Auto.
        public static string NormalizeFallback(string? fallback, bool windows) =>
            Is(fallback, TensorRt) ? TensorRt
            : windows && Is(fallback, TensorRtRtx) ? TensorRtRtx
            : Auto;

        // A saved backend as this version keeps it, and the engine fallback it implies (null: none):
        // TensorRT -> CUDA with the TensorRT fallback, TensorRT-RTX -> CUDA with TensorRT-RTX. Others
        // stay as saved (one from a newer version too, read as Auto).
        public static (string Backend, string? Fallback) Migrate(string? saved) =>
            Is(saved, TensorRt) ? (Cuda, TensorRt)
            : Is(saved, TensorRtRtx) ? (Cuda, TensorRtRtx)
            : (saved ?? Auto, null);

        // The --backend for CUDA with this engine fallback (Linux: TensorRT only, so cuda).
        public static string CudaCliName(string? fallback, bool windows) => NormalizeFallback(fallback, windows) switch
        {
            TensorRt when windows => CliTensorRt,
            TensorRtRtx => CliTensorRtRtx,
            _ => CliCuda,
        };

        public static bool IsCudaCli(string? cliBackend) => cliBackend is CliCuda or CliTensorRt or CliTensorRtRtx;

        // The backends asked for --list-devices, in order, until one lists a device. CUDA's own list
        // (TensorRT's library, which libaji serves from its built-in kernels when TensorRT isn't
        // installed), and TensorRT-RTX's when its component is installed: first with the TensorRT-RTX
        // fallback, after CUDA's otherwise (the same cards, under the same PCI-address ids). Auto on
        // Windows then DirectML.
        public static string[] DeviceQueryOrder(string? choice, string? fallback, bool trtRtxInstalled) =>
            DeviceQueryOrder(choice, fallback, trtRtxInstalled, OperatingSystem.IsWindows());

        public static string[] DeviceQueryOrder(string? choice, string? fallback, bool trtRtxInstalled, bool windows)
        {
            var normalized = Normalize(choice, windows);
            if (normalized == DirectMl)
            {
                return [CliDirectMl];
            }
            if (!windows)
            {
                return [CliCuda];
            }
            string[] cuda = normalized == Cuda && NormalizeFallback(fallback, windows) == TensorRtRtx ? [CliTensorRtRtx, CliCuda]
                : normalized == Cuda && NormalizeFallback(fallback, windows) == TensorRt ? [CliCuda]
                : trtRtxInstalled ? [CliCuda, CliTensorRtRtx]
                : [CliCuda];
            return normalized == Auto ? [.. cuda, CliDirectMl] : cuda;
        }

        // A --list-devices list from cliBackend, split into the devices it can upscale on and the NVIDIA
        // GPUs CUDA can't run on: too old (below compute capability 7.5), or ones that need TensorRT,
        // which isn't installed (RTX 20 / GTX 16 series: the built-in kernels run from the RTX 30
        // series on). CUDA's list follows the engine fallback's engines (CudaRuntime.StateOf),
        // TensorRT-RTX's the 7.5 minimum; DirectML runs on every device it lists. In a PC with an old
        // and a new NVIDIA GPU, only the old one is left out.
        public static (List<BackendDevice> Usable, List<BackendDevice> Unusable) SplitDevices(
            string cliBackend, IEnumerable<BackendDevice> devices, CudaRuntime runtime, string? fallback, bool windows)
        {
            var list = devices.ToList();
            Func<BackendDevice, bool> usable = cliBackend switch
            {
                CliTensorRtRtx => d => GpuSupport.TensorRtCapable(d.ComputeCapability),
                CliCuda or CliTensorRt => d => GpuSupport.CudaUsable(runtime.StateOf(fallback, d.ComputeCapability, windows)),
                _ => _ => true,
            };
            return (list.Where(usable).ToList(), list.Where(d => !usable(d)).ToList());
        }

        // The listed NVIDIA GPUs CUDA can't run here only because TensorRT isn't installed.
        public static List<BackendDevice> NeedingTensorRt(IEnumerable<BackendDevice> unusable, CudaRuntime runtime, string? fallback, bool windows) =>
            unusable.Where(d => runtime.StateOf(fallback, d.ComputeCapability, windows) == CudaState.NeedsTensorRt).ToList();

        // How to get TensorRT: App Settings > Components, or in the AppImage (which has none), what
        // its first-launch install is doing (AppImageTensorRtState).
        public static string InstallTensorRtText(bool windows, AppImageTensorRt appImage) =>
            windows ? "Install it from App Settings > Components." : appImage switch
            {
                AppImageTensorRt.Declined => "Run the AppImage with --tensorrt to install it.",
                AppImageTensorRt.Downloading => "It's still downloading; restart MangaJaNai GUI once it's done.",
                AppImageTensorRt.DownloadFailed => "It failed to download (offline?); it tries again on the next launch.",
                AppImageTensorRt.Missing => "It installs on the next launch.",
                _ => "Install it from App Settings > Components.",
            };

        public static bool IsAppImage => !OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 };

        // The AppImage's data folder, where its AppRun keeps the pack store install's lock and log and
        // the TensorRT decline mark (MANGAJANAI_APPIMAGE_DATA, which AppRun sets).
        public static string AppImageDataDirectory =>
            Environment.GetEnvironmentVariable("MANGAJANAI_APPIMAGE_DATA") is { Length: > 0 } dir ? dir
            : Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"), "MangaJaNaiGUI");

        // Why the AppImage has no TensorRT, from AppRun's files in dataDir: turned down ("declined" in
        // components.json) or off by default and not asked for (no .tensorrt-wanted from --tensorrt),
        // which count only with a GPU that runs the built-in CUDA kernels, since AppRun installs
        // TensorRT anyway where CUDA needs it; still downloading (its install's lock, held by a live
        // process), failed (its log says so), or none of these (it installs on the next launch).
        // nativeGpu: an NVIDIA GPU of compute capability 8.0+. pidAlive: whether a process runs (tests).
        public static AppImageTensorRt AppImageTensorRtState(string dataDir, bool nativeGpu, Func<int, bool>? pidAlive = null)
        {
            if (nativeGpu && (ComponentsFile.TensorRtDeclined(dataDir) || !File.Exists(Path.Combine(dataDir, ".tensorrt-wanted"))))
            {
                return AppImageTensorRt.Declined;
            }
            pidAlive ??= pid => Directory.Exists($"/proc/{pid}");
            var lockText = ComponentsFile.TryRead(Path.Combine(dataDir, ".fetch.lock"))?.Trim();
            if (int.TryParse(lockText, out int lockPid) && pidAlive(lockPid))
            {
                return AppImageTensorRt.Downloading;
            }
            var log = ComponentsFile.TryRead(Path.Combine(dataDir, "fetch.log"));
            return log?.Contains("install failed", StringComparison.Ordinal) == true
                ? AppImageTensorRt.DownloadFailed
                : AppImageTensorRt.Missing;
        }

        // This process's AppImage state (NotAppImage elsewhere).
        public static AppImageTensorRt CurrentAppImageTensorRt(bool nativeGpu) =>
            IsAppImage ? AppImageTensorRtState(AppImageDataDirectory, nativeGpu) : AppImageTensorRt.NotAppImage;

        // When no backend listed a device it can use: why, if the reason is NVIDIA GPUs CUDA can't run
        // on (unusable) while CUDA is chosen, or Auto on Linux, where CUDA is the only backend; null
        // otherwise (Auto on Windows has DirectML for them).
        public static string? UnusableGpuMessage(string? choice, string? fallback, IReadOnlyList<BackendDevice> unusable, CudaRuntime runtime, bool windows, AppImageTensorRt appImage = AppImageTensorRt.NotAppImage)
        {
            var normalized = Normalize(choice, windows);
            if (unusable.Count == 0 || normalized == DirectMl || (normalized == Auto && windows))
            {
                return null;
            }
            if (NeedingTensorRt(unusable, runtime, fallback, windows) is { Count: > 0 } needs)
            {
                return GpuSupport.NeedsTensorRtText([.. needs.Select(d => d.Name)], runtime.Native) + " " +
                       (windows ? "Install it from App Settings > Components, or choose DirectML." : InstallTensorRtText(windows, appImage));
            }
            var names = GpuSupport.Describe(unusable.GroupBy(d => d.Name).Select(g => (g.Key, g.First().ComputeCapability ?? "?")));
            return GpuSupport.TooOldMessage(names, windows);
        }

        // Auto went on to DirectML (Windows) because the NVIDIA GPUs need TensorRT, which isn't
        // installed: the line saying so; null when that isn't why.
        public static string? AutoDirectMlNote(IReadOnlyList<BackendDevice> unusable, CudaRuntime runtime, string? fallback, bool windows)
        {
            if (!windows || NeedingTensorRt(unusable, runtime, fallback, windows) is not { Count: > 0 } needs)
            {
                return null;
            }
            return "Using DirectML. " + GpuSupport.NeedsTensorRtText([.. needs.Select(d => d.Name)], runtime.Native) +
                   " Install it from App Settings > Components to upscale on CUDA.";
        }

        // The --backend for queries about what an upscale runs on (--model-info), given the backend
        // whose list supplied the devices (null when none listed any: the CLI picks): DirectML's, or
        // CUDA with the chosen engine fallback (Auto: Auto's).
        public static string UpscaleBackend(string? choice, string? fallback, string? listedBy) =>
            UpscaleBackend(choice, fallback, listedBy, OperatingSystem.IsWindows());

        public static string UpscaleBackend(string? choice, string? fallback, string? listedBy, bool windows) =>
            listedBy is null ? CliAuto
            : listedBy == CliDirectMl ? CliDirectMl
            : Normalize(choice, windows) == Cuda ? CudaCliName(fallback, windows)
            : CliCuda;

        // The --backend an upscale runs with: UpscaleBackend's, except Auto on Windows that found
        // CUDA devices runs as auto, so that on a GPU without TensorRT the CLI runs a model the
        // built-in CUDA kernels can't on DirectML instead (and says so). The --device it gets is the
        // same card on every backend (its PCI address).
        public static string RunBackend(string? choice, string? fallback, string? listedBy, bool windows)
        {
            var backend = UpscaleBackend(choice, fallback, listedBy, windows);
            return windows && Normalize(choice, windows) == Auto && IsCudaCli(backend) ? CliAuto : backend;
        }

        public static string DisplayName(string cliBackend) => cliBackend switch
        {
            CliCuda or CliTensorRt or CliTensorRtRtx => Cuda,
            CliDirectMl => DirectMl,
            _ => Auto,
        };

        // App Settings' line for what upscales.
        public static string UsingText(string cliBackend) => cliBackend switch
        {
            CliTensorRt => "Using CUDA, with TensorRT engines for the models the built-in CUDA kernels can't run.",
            CliTensorRtRtx => "Using CUDA, with TensorRT-RTX engines for the models the built-in CUDA kernels can't run. If TensorRT-RTX can't run on this GPU, TensorRT is used instead.",
            _ => $"Using {DisplayName(cliBackend)}.",
        };

        // App Settings' setup check: with DirectML chosen while an NVIDIA GPU that CUDA can use is
        // listed (nvidiaDevices, as Auto finds them, listed by nvidiaBackend), the line saying Auto
        // would be much faster there; null otherwise. Names the selected device when it's one of them
        // (ids are the card's PCI address on every backend), else the first.
        public static string? FasterBackendHint(string? choice, IReadOnlyList<BackendDevice>? nvidiaDevices, string? nvidiaBackend, string? selectedDeviceId)
        {
            if (Normalize(choice) != DirectMl || nvidiaDevices is not { Count: > 0 } || !IsCudaCli(nvidiaBackend))
            {
                return null;
            }
            var device = nvidiaDevices.FirstOrDefault(d => d.Id == selectedDeviceId) ?? nvidiaDevices[0];
            return $"{Cuda} is much faster on {device.Name}.";
        }

        // The TensorRT-RTX engine fallback runs on the trt-rtx component (its own runtime; it doesn't
        // need TensorRT's). Names it when it's missing, as App Settings > Components lists it; null
        // when another fallback (or backend) is chosen or it's installed.
        public static string? MissingComponentsMessage(string? choice, string? fallback, bool trtRtxInstalled) =>
            Normalize(choice) != Cuda || NormalizeFallback(fallback) != TensorRtRtx || trtRtxInstalled
                ? null
                : "The TensorRT-RTX engine fallback needs the \"TensorRT-RTX\" component. Install it in App Settings > Components, or choose another engine fallback.";

        // App Settings' line while CUDA runs on its built-in kernels alone (CudaState.NativeOnly): every
        // RTX 30 and newer PC on the defaults, so information, not a push to install TensorRT.
        // directMl: Auto on Windows, where the CLI runs those models on DirectML instead.
        public static string NativeOnlyNote(bool directMl, bool windows, AppImageTensorRt appImage = AppImageTensorRt.NotAppImage) =>
            "CUDA runs on its built-in kernels. TensorRT is optional, only needed for custom models they can't run" +
            (directMl ? "; with Auto, those run on DirectML." : ".") + " " +
            (windows || appImage == AppImageTensorRt.NotAppImage ? "Add it from Components if you need it." : appImage switch
            {
                AppImageTensorRt.Declined => "Run the AppImage with --tensorrt to add it.",
                _ => InstallTensorRtText(windows, appImage),
            });

        // The status bar's short form of a BACKEND_FALLBACK line (the full line is its tooltip):
        // "TensorRT-RTX failed; using TensorRT" (at start), "CUDA failed for <model>; using DirectML"
        // (one model), "CUDA needs TensorRT here; using DirectML" (Auto, at start). Anything else as it is.
        public static string BackendFallbackSummary(string line)
        {
            // "<failed> failed[ for <model>] (<why>); using <instead> instead|for it": <why> is found by
            // its balanced parentheses from the end, so model names may hold spaces (and the reason
            // parentheses of its own).
            var m = Regex.Match(line, @"\); using (?<instead>\S+) (?:instead|for it)$");
            if (m.Success)
            {
                int depth = 0, open = -1;
                for (int i = m.Index; i >= 0 && open < 0; i--)
                {
                    if (line[i] == ')')
                    {
                        depth++;
                    }
                    else if (line[i] == '(' && --depth == 0)
                    {
                        open = i;
                    }
                }
                if (open > 0 && line[open - 1] == ' ')
                {
                    var head = line[..(open - 1)];
                    var instead = m.Groups["instead"].Value;
                    int at = head.IndexOf(" failed for ", StringComparison.Ordinal);
                    if (at > 0)
                    {
                        return $"{head[..at]} failed for {head[(at + " failed for ".Length)..]}; using {instead}";
                    }
                    if (head.EndsWith(" failed", StringComparison.Ordinal) && !head[..^" failed".Length].Contains(' '))
                    {
                        return $"{head[..^" failed".Length]} failed; using {instead}";
                    }
                }
            }
            m = Regex.Match(line, @"; using (?<instead>\S+) instead$");
            if (m.Success)
            {
                return line.Contains("TensorRT component", StringComparison.Ordinal)
                    ? $"CUDA needs TensorRT here; using {m.Groups["instead"].Value}"
                    : $"Using {m.Groups["instead"].Value} instead";
            }
            return line;
        }

        // The CLI's "Upscaling with <backend> on <GPU>" line (one per GPU, as each starts): the backend
        // ("CUDA", "CUDA (TensorRT-RTX)", "DirectML") and the GPU; null for any other line.
        public static (string Backend, string Gpu)? RunLine(string line)
        {
            var m = Regex.Match(line, @"^Upscaling with (?<backend>CUDA(?: \([^)]*\))?|DirectML|\S+) on (?<gpu>.+)$");
            return m.Success ? (m.Groups["backend"].Value, m.Groups["gpu"].Value) : null;
        }

        // App Settings' line once a run said where it upscales, when that isn't the backend the device
        // list was for (CUDA's list, and the CLI went on to DirectML): null when it's the same.
        public static string? RunBackendText(string listedCliBackend, string runBackend, string gpu) =>
            IsCudaCli(listedCliBackend) && runBackend == "DirectML"
                ? $"Using DirectML on {gpu}: the last upscale couldn't start on CUDA."
                : null;
    }

    // Why the AppImage has no TensorRT (UpscaleBackends.AppImageTensorRtState).
    public enum AppImageTensorRt
    {
        NotAppImage,
        // turned down with --no-tensorrt, or off by default (RTX 30 series and newer) and not asked for
        // with --tensorrt
        Declined,
        // the first-launch install is still running
        Downloading,
        // the last install failed (offline); it runs again on the next launch
        DownloadFailed,
        // none of these: the next launch installs it
        Missing,
    }
}
