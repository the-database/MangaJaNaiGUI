using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MangaJaNaiConverterGui.Services
{
    // Which NVIDIA GPUs the CUDA backend (libaji's built-in CUDA kernels, TensorRT and TensorRT-RTX
    // engines for the rest) runs on. MangaJaNaiUpdater compiles this file too (linked in its
    // project), so the app and the updater share one rule.
    public static class GpuSupport
    {
        // The shipped TensorRT (11, on CUDA 13) and TensorRT-RTX start at compute capability 7.5:
        // Turing, the RTX 20 / GTX 16 series. Older NVIDIA GPUs (GTX 10 series
        // and earlier, Volta) count as no NVIDIA GPU here: they upscale on DirectML. The PTX builder
        // pack can't help them, since PTX only compiles forward to newer GPUs. The TensorRT packs
        // follow this minimum.
        public static readonly (int Major, int Minor) TrtMinComputeCapability = (7, 5);

        // libaji's built-in CUDA kernels without TensorRT (aji_cuda) run from Ampere, the RTX 30
        // series, on. An RTX 20 / GTX 16 series GPU needs the TensorRT component for CUDA.
        public static readonly (int Major, int Minor) NativeMinComputeCapability = (8, 0);

        // The oldest GPU CUDA runs on: compute capability 7.5 with engines (TensorRT, or TensorRT-RTX
        // where it runs), 8.0 on the built-in kernels alone, null when it can't run at all.
        public static (int Major, int Minor)? CudaMinComputeCapability(bool enginesInstalled, bool nativeAvailable) =>
            enginesInstalled ? TrtMinComputeCapability : nativeAvailable ? NativeMinComputeCapability : null;

        // How CUDA runs on a GPU of this compute capability ("8.6"; null or unparseable: unknown,
        // which counts as a GPU engines run on, as before the built-in kernels ran alone).
        public static CudaState CudaStateOf(string? computeCapability, bool enginesInstalled, bool nativeAvailable) =>
            CudaStateOf(ParseComputeCapability(computeCapability), enginesInstalled, nativeAvailable);

        public static CudaState CudaStateOf((int Major, int Minor)? cc, bool enginesInstalled, bool nativeAvailable)
        {
            if (cc is { } c && c.CompareTo(TrtMinComputeCapability) < 0)
            {
                return CudaState.TooOld;
            }
            if (enginesInstalled)
            {
                return CudaState.Full;
            }
            return nativeAvailable && cc is { } known && known.CompareTo(NativeMinComputeCapability) >= 0
                ? CudaState.NativeOnly
                : CudaState.NeedsTensorRt;
        }

        public static bool CudaUsable(CudaState state) => state is CudaState.Full or CudaState.NativeOnly;

        // "NVIDIA GeForce RTX 2080 needs the TensorRT component for CUDA: the built-in CUDA kernels
        // need an RTX 30 series or newer GPU." (names: the GPUs in CudaState.NeedsTensorRt.) Without
        // the built-in kernels beside libaji, CUDA needs TensorRT on any GPU.
        public static string NeedsTensorRtText(IReadOnlyCollection<string> names, bool nativeAvailable)
        {
            var distinct = names.Distinct().ToList();
            if (!nativeAvailable || distinct.Count == 0)
            {
                return "CUDA needs the TensorRT component here.";
            }
            return $"{string.Join(" and ", distinct)} {(distinct.Count == 1 ? "needs" : "need")} the TensorRT component for CUDA: " +
                   "the built-in CUDA kernels need an RTX 30 series or newer GPU.";
        }

        public static bool TensorRtCapable(int major, int minor) =>
            (major, minor).CompareTo(TrtMinComputeCapability) >= 0;

        // From --list-devices' "major.minor". Unknown (null, an older backend, unparseable) counts as
        // capable, and the backend decides as before.
        public static bool TensorRtCapable(string? computeCapability) =>
            ParseComputeCapability(computeCapability) is not { } cc || TensorRtCapable(cc.Major, cc.Minor);

        public static (int Major, int Minor)? ParseComputeCapability(string? computeCapability)
        {
            var parts = (computeCapability ?? "").Trim().Split('.');
            return parts.Length == 2 &&
                   int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major) &&
                   int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
                ? (major, minor)
                : null;
        }

        // Whether TensorRT-RTX is the default on a GPU: the GPUs TensorRT-RTX 1.7 supports, Turing
        // (7.5), consumer Ampere (8.6), Ada (8.9) and Blackwell (12.x). Data-center 8.0, 9.0 and 10.0
        // aren't supported. The updater recommends trt-rtx there, and CUDA's Auto engine fallback
        // takes it there (mangajanai_upscale's rule).
        public static bool TensorRtRtxDefault(int major, int minor) =>
            (major == 7 && minor == 5) || (major == 8 && (minor == 6 || minor == 9)) || major >= 12;

        // From --list-devices' "major.minor"; unknown counts as no.
        public static bool TensorRtRtxDefault(string? computeCapability) =>
            ParseComputeCapability(computeCapability) is { } cc && TensorRtRtxDefault(cc.Major, cc.Minor);

        // "NVIDIA GeForce GTX 1080 (compute 6.1)", joined with " + " for several.
        public static string Describe(IEnumerable<(string Name, string ComputeCapability)> gpus) =>
            string.Join(" + ", gpus.Select(g => $"{g.Name} (compute {g.ComputeCapability})"));

        // Why CUDA can't run when every NVIDIA GPU is too old for it (tooOld: Describe's text).
        public static string TooOldMessage(string tooOld, bool windows) =>
            $"CUDA needs an NVIDIA GeForce RTX 20 / GTX 16 series or newer GPU (compute capability " +
            $"{TrtMinComputeCapability.Major}.{TrtMinComputeCapability.Minor}+), and {tooOld} is older. " +
            (windows
                ? "Choose DirectML in App Settings, which runs on this GPU."
                : "On Linux, MangaJaNai GUI runs on CUDA only, so it can't upscale on this GPU.");

        // An NVIDIA GPU as NVML reports it (MangaJaNaiUpdater).
        public sealed record NvidiaGpu(string Name, int Major, int Minor)
        {
            public string Sm => $"sm{Major}{Minor}";
            public bool TensorRtCapable => GpuSupport.TensorRtCapable(Major, Minor);
            // CUDA runs here without TensorRT (the built-in kernels: RTX 30 series and newer)
            public bool NativeCapable => (Major, Minor).CompareTo(NativeMinComputeCapability) >= 0;
        }

        // The NVIDIA GPUs TensorRT can use, as the updater reports them: whether there is one, their
        // generations ("sm86, sm120", each once) and names (" + "), and the GPUs left out as too old
        // (Describe's text, "" if none). A machine with only old GPUs has no NVIDIA GPU here.
        public static (bool HasNvidia, string Sm, string GpuName, string TooOld) Summarize(IEnumerable<NvidiaGpu> gpus)
        {
            var list = gpus.ToList();
            var usable = list.Where(g => g.TensorRtCapable).ToList();
            var tooOld = Describe(list.Where(g => !g.TensorRtCapable).Select(g => (g.Name, $"{g.Major}.{g.Minor}")));
            return usable.Count == 0
                ? (false, "", "", tooOld)
                : (true, string.Join(", ", usable.Select(g => g.Sm).Distinct()), string.Join(" + ", usable.Select(g => g.Name)), tooOld);
        }

        // Whether one of the GPUs runs CUDA without TensorRT (the built-in kernels, compute capability
        // 8.0+): there TensorRT is recommended, elsewhere CUDA needs it.
        public static bool HasNativeGpu(IEnumerable<NvidiaGpu> gpus) => gpus.Any(g => g.NativeCapable);

        // The TensorRT builder packs for the GPU generations in sm ("sm86, sm120"): each one's own pack
        // if published, else the PTX fallback (a newer generation than the packs know).
        public static List<string> BuilderPacks(IEnumerable<string> published, string sm)
        {
            var names = published.ToHashSet();
            var packs = new List<string>();
            foreach (var s in sm.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var pack = names.Contains($"trt-{s}") ? $"trt-{s}" : "trt-ptx";
                if (!packs.Contains(pack))
                {
                    packs.Add(pack);
                }
            }
            return packs;
        }
    }

    // How the CUDA backend runs on one NVIDIA GPU (GpuSupport.CudaStateOf).
    public enum CudaState
    {
        // engines installed (TensorRT, or TensorRT-RTX where it runs): the built-in CUDA kernels
        // first, engines for the models they can't run
        Full,
        // no engines, on an RTX 30 series or newer GPU: the built-in CUDA kernels alone; a model they
        // can't run fails (Auto on Windows: runs on DirectML)
        NativeOnly,
        // no engines, and the built-in kernels can't run here (an RTX 20 / GTX 16 series GPU, a GPU
        // whose compute capability isn't known, or no aji_cuda beside libaji)
        NeedsTensorRt,
        // older than compute capability 7.5: CUDA can't run here
        TooOld,
    }
}
