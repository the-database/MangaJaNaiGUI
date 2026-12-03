// MangaJaNaiUpdater — keeps an installed MangaJaNai GUI folder up to date in place, and
// manages its component packs (the in-app component manager and the installer shell this). Ships at
// the install root next to MangaJaNaiConverterGui.exe (on Linux, in the tarball install). Ported from
// VideoJaNaiUpdater.
//
//   MangaJaNaiUpdater.exe --check        prints UPDATE_AVAILABLE <ver> | UP_TO_DATE <ver>
//   MangaJaNaiUpdater.exe --download     downloads + unpacks the update into update-staging/, prints UPDATE_READY <ver>
//   MangaJaNaiUpdater.exe --apply        waits for the app to close, applies (staged or freshly downloaded), relaunches
//                         [--no-relaunch] the app's install-on-close: no relaunch; failures go to update-error.txt
//   MangaJaNaiUpdater.exe --components [--json]  detect GPU, list installed/available packs + recommendation
//   MangaJaNaiUpdater.exe --install X    download + install component pack X
//   MangaJaNaiUpdater.exe --remove X     delete component pack X's files (trt-runtime: TensorRT is
//                                        then declined, see below)
//   MangaJaNaiUpdater.exe --decline tensorrt   turn TensorRT down (the Inno installer, when its box is
//                                        unticked): automatic installs leave it out from now on
//   MangaJaNaiUpdater.exe --auto         install everything the detected hardware needs (or refresh stale packs)
//                         [--include <packs>] also these packs
//                         [--exclude <packs>] not these packs, even where they'd be installed by default
//                         Both take "tensorrt" for the TensorRT component (the runtime, the builder
//                         packs and TensorRT-RTX: every trt-* pack): --exclude tensorrt also declines
//                         it from now on, --include tensorrt installs what this hardware needs of it
//                         and clears that (App Settings > Components installs TensorRT this way)
//   MangaJaNaiUpdater.exe --recommend    KEY=value hardware summary for the Inno installer
//   MangaJaNaiUpdater.exe --storage --json            where this copy keeps its packs (App Settings > Storage)
//   MangaJaNaiUpdater.exe --storage inside|shared|DIR keep them there from now on; the packs move along
//
// An update is the latest GitHub release's full package (MangaJaNaiGUI-full-package-<ver>.zip on
// Windows, MangaJaNaiGUI-v<ver>-linux-x64.tar.gz on Linux, both rooted at MangaJaNaiConverterGui-v<ver>/).
// Files the previous version shipped (manifest.json "files") that the new one no longer has are removed; manifest.json "user_preserve" paths are never touched.
// Saved settings and user models live in %APPDATA%\MangaJaNaiConverterGui (~/.config on Linux), outside
// the install.
//
// Component packs are subsets of the install (the TensorRT runtime, per-GPU-generation builder
// resources, the default ONNX models, the TensorRT-RTX backend), emitted by BuildMangaJaNai as
// component-<name>.7z + packs.json release assets (RID-suffixed on Linux: component-<name>-linux-x64.7z +
// packs-linux-x64.json, on the same release). Archives are rooted at the install dir, so
// extraction is installation; packs.json carries each pack's file list, so removal is deletion.
// Installed state lives in components.json at the install root. Packs always come from the installed
// version's release, so they match its builds.
//
// TensorRT is optional: libaji's built-in CUDA kernels (aji_cuda, in the core) run on GeForce RTX 30
// and newer without it (a model they can't run fails there, or runs on DirectML under Auto), while
// RTX 20 / GTX 16 series GPUs need it for CUDA (on Windows they use DirectML without it). Turning it
// down ("declined": ["tensorrt"] in components.json) makes --auto leave out the TensorRT packs that
// aren't installed; the ones that are stay up to date (--auto --exclude tensorrt leaves them all out
// for that run). Set by --decline tensorrt, --auto --exclude tensorrt and --remove trt-runtime,
// written before any download; cleared by --install of a trt-* pack and --auto --include tensorrt.
// Not set where CUDA needs TensorRT (Linux with only RTX 20 / GTX 16 series GPUs: no DirectML). A
// components.json with only the mark (a store install keeps it so) records no packs. The rules are
// TensorRtChoice's and ComponentsFile's (the app's Services/ComponentChoices.cs, compiled in here).
//
// Shared pack store: when manifest.json pins a shared runtime release ("runtime": its index URL and
// SHA-256) and aji-runtime(.exe) ships beside this updater, the same packs (TensorRT, the builder
// packs, TensorRT-RTX's runtime, the models) live in a pack store instead (the-database/aji-runtime),
// as app "mangajanai-gui". Which store is aji-runtime's choice: the settings file aji-runtime.conf
// beside it, else the per-user store shared with the other apps (%LOCALAPPDATA%\the-database\aji or
// ~/.local/share/the-database/aji). Each install, removal and --auto is one `aji-runtime ensure` with
// the full set this install uses, which also writes inference/aji-runtime.json (libaji and the app
// read it). Files an older version installed into the install folder are taken over by the store
// (matched by SHA-256) and then deleted here. The pack names, --components --json and the exit codes
// stay the same, so the app and the installer don't change. The uninstaller runs `aji-runtime unref`.
// Each copy has its own ref (StoreCopy): the copy the setup installer made keeps the plain id; any
// other Windows copy (a portable zip, a copy of the installed folder) passes --per-copy --app-path
// <its exe>. The packs count as installed only when the ref show reads names this copy's exe and
// inference/aji-runtime.json is there; another copy's ref is never changed or dropped. A zip copy that
// has no settings file and no packs yet gets `store = runtime` (inside its folder, relative, so the
// folder can be moved or copied to another PC); --storage switches it (aji-runtime use) for App
// Settings > Storage. The package never ships aji-runtime.conf, and updates preserve it.
//
// Dev overrides: MANGAJANAI_UPDATE_URL=<url> reads the latest release from another GitHub-style
// releases/latest endpoint (a fork's, or a local test server's); MANGAJANAI_PACKS_DIR=<dir> reads
// packs.json + component-*.7z from a local directory; MANGAJANAI_RUNTIME_MIRROR=<dir> installs the
// store packs from a folder holding the runtime release's packs-<platform>.json and archives;
// AJI_RUNTIME_STORE=<dir> (read by aji-runtime) points the store at a test folder (and overrides
// aji-runtime.conf; to test the per-copy behaviour set LOCALAPPDATA to a scratch folder instead);
// MANGAJANAI_SETUP_LOCATION=<dir> stands in for the setup installer's uninstall entry ("" for none);
// MANGAJANAI_TEST_GPUS="<name>:<major>.<minor>;..." stands in for the NVIDIA GPUs NVML finds ("none":
// no NVIDIA GPU), to check the recommendations for hardware this PC doesn't have.

using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using MangaJaNaiConverterGui.Services;
using MangaJaNaiUpdater;
using static Downloader;

// The app was MangaJaNaiConverterGui until 2.0. Its exe, the package's root folder and %APPDATA% folder
// keep that name (AppName), so existing installs and older updaters keep working; users see DisplayName.
const string AppName = "MangaJaNaiConverterGui";
const string DisplayName = "MangaJaNai GUI";
const string Repo = "the-database/MangaJaNaiGUI";
string? updateUrl = Environment.GetEnvironmentVariable("MANGAJANAI_UPDATE_URL") is { Length: > 0 } url ? url : null;

// Single-file exe: BaseDirectory is the folder the exe runs from = the install root.
string installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, '/');
string localManifest = Path.Combine(installDir, "manifest.json");
string appExe = ReadManifestString(localManifest, "app_executable", $"{AppName}.exe");
string archiveTool = ReadManifestString(localManifest, "archive_tool", "7za.exe");
// Release assets are shared across platforms on one tag, suffixed by RID on Linux (…-linux-x64.tar.gz,
// packs-linux-x64.json, component-*-linux-x64.7z). Windows keeps its unsuffixed names. This RID picks
// our platform's assets from a release that carries both.
string platformRid = ReadManifestString(localManifest, "platform", "win-x64");
bool isWinRid = platformRid == "win-x64";

// NVML ships in the NVIDIA driver as nvml.dll on Windows and libnvidia-ml.so.1 on Linux; remap the
// DllImport library name on Linux so DetectGpu works without per-OS P/Invoke declarations.
if (!OperatingSystem.IsWindows())
{
    NativeLibrary.SetDllImportResolver(typeof(Nvml).Assembly, (name, asm, search) =>
        name == "nvml.dll" ? NativeLibrary.Load("libnvidia-ml.so.1", asm, search) : IntPtr.Zero);
}

// The shared pack store: the runtime release this package pins, and the tool that manages the store.
string ajiRuntime = Path.Combine(installDir, OperatingSystem.IsWindows() ? "aji-runtime.exe" : "aji-runtime");
string? runtimeIndexUrl = ReadManifestNested(localManifest, "runtime", "index_url");
string? runtimeIndexSha = ReadManifestNested(localManifest, "runtime", "index_sha256");
string? runtimeMirror = Environment.GetEnvironmentVariable("MANGAJANAI_RUNTIME_MIRROR") is { Length: > 0 } mirror ? mirror : null;
bool storeMode = (runtimeIndexUrl is not null && runtimeIndexSha is not null || runtimeMirror is not null) && File.Exists(ajiRuntime);
const string StoreAppId = StoreCopy.AppId;
// Why TensorRT can't be turned down here (--decline, --exclude tensorrt).
const string TensorRtRequiredText = "TensorRT not declined: CUDA needs it on this PC's NVIDIA GPU (RTX 20 / GTX 16 series).";
string inferenceDir = Path.Combine(installDir, "inference");
// Each copy has its own ref (StoreCopy): the setup installer's copy the plain id, any other Windows copy
// a per-copy id derived from its path. On Linux every install keeps the plain id.
bool zipCopy = OperatingSystem.IsWindows() && !StoreCopy.IsSetupInstall(installDir, StoreCopy.SetupInstallLocations());
string appPath = Path.Combine(installDir, appExe);
string[] StoreIdArgs() => zipCopy ? ["--app-id", StoreAppId, "--per-copy", "--app-path", appPath] : ["--app-id", StoreAppId];
string insideStoreDir = Path.Combine(installDir, StoreCopy.InsideStore);

string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "--check";

// --auto --include / --exclude <packs> (comma-separated; "tensorrt" is the TensorRT component)
HashSet<string> AutoList(string flag) =>
    mode == "--auto" && Array.FindIndex(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase)) is int at and >= 0 && at + 1 < args.Length
        ? args[at + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var autoInclude = AutoList("--include");
var autoExclude = AutoList("--exclude");
// This run's change to TensorRT's declined mark (SetTensorRtDeclined), null for none.
bool? tensorRtDeclineChange = null;

// A background --download unpacks the update here (inside the install, so each install has its own),
// and --apply installs from it without downloading again. ready.json marks it complete.
string stagingRoot = Path.Combine(installDir, "update-staging");
string stagingMarker = Path.Combine(stagingRoot, "ready.json");
// An update that failed to install, for the app to show on its next start.
string updateErrorFile = Path.Combine(installDir, "update-error.txt");

try
{
    switch (mode)
    {
        case "--check":
            await CheckAsync();
            return 0;
        case "--download":
            return await DownloadAsync();
        case "--apply":
            return await ApplyAsync(args.Contains("--no-relaunch"));
        case "--components" when args.Contains("--json"):
        {
            // Exactly one JSON object on stdout, for the app's component manager. Anything printed
            // on the way (e.g. a pack index that can't be fetched) goes into the object's "notes"
            // instead of ahead of it.
            var stdout = Console.Out;
            var notes = new StringWriter();
            Console.SetOut(notes);
            try
            {
                DefaultZipStore();
                await ComponentsAsync(null, json: true, jsonOut: stdout, notes: notes);
            }
            finally
            {
                Console.SetOut(stdout);
            }
            return 0;
        }
        case "--components":
            DefaultZipStore();
            await ComponentsAsync(null);
            return 0;
        case "--install":
            DefaultZipStore();
            return await InstallComponentAsync(args.Length > 1 ? args[1] : "");
        case "--remove":
            DefaultZipStore();
            return RemoveComponent(args.Length > 1 ? args[1] : "");
        case "--decline":
            return Decline(args.Length > 1 ? args[1] : "");
        case "--auto":
            DefaultZipStore();
            return await AutoComponentsAsync();
        case "--storage" when args.Length > 1 && args[1].Equals("--json", StringComparison.OrdinalIgnoreCase):
            return StorageJson();
        case "--storage" when args.Length > 1:
            return StorageSwitch(args[1]);
        case "--recommend":
            return await RecommendAsync();
        default:
            Console.WriteLine("Usage: MangaJaNaiUpdater [--check|--download|--apply [--no-relaunch]|--components [--json]|--install <pack>|--remove <pack>|--decline tensorrt|--auto [--include <packs>] [--exclude <packs>]|--recommend|--storage --json|--storage inside|shared|<folder>]");
            return 2;
    }
}
catch (Exception ex)
{
    Console.WriteLine($"Updater error: {ex.Message}");
    return 1;
}

// ---- modes ---------------------------------------------------------------------------------

async Task CheckAsync()
{
    string latest = await GetLatestTagAsync();
    string local = ReadLocalVersion();
    if (IsNewer(latest, local))
    {
        Console.WriteLine($"UPDATE_AVAILABLE {latest}");
    }
    else
    {
        Console.WriteLine($"UP_TO_DATE {local}");
    }
}

async Task<int> DownloadAsync()
{
    var release = await GetLatestReleaseAsync();
    string local = ReadLocalVersion();
    if (!IsNewer(release.Tag, local))
    {
        Console.WriteLine($"UP_TO_DATE {local}");
        return 0;
    }
    if (ReadStaged(release.Tag) is null)
    {
        await StageAsync(release);
    }
    Console.WriteLine($"UPDATE_READY {release.Tag}");
    return 0;
}

async Task<int> ApplyAsync(bool noRelaunch)
{
    // The app quits right after starting us; wait for it, and anything else running from the install
    // (a background --download), to release file locks.
    if (!WaitForInstallProcesses(TimeSpan.FromSeconds(60)))
    {
        if (noRelaunch)
        {
            // Another window is still open; installing on its close covers it.
            return 0;
        }
        Console.WriteLine($"Close all {DisplayName} windows, then try again.");
        return 1;
    }

    try
    {
        var release = await GetLatestReleaseAsync();
        string local = ReadLocalVersion();
        if (!IsNewer(release.Tag, local))
        {
            Console.WriteLine($"Already up to date (v{local}).");
            TryDelete(() => Directory.Delete(stagingRoot, true));
        }
        else
        {
            Console.WriteLine($"Updating from v{local} to v{release.Tag}...");
            string root = ReadStaged(release.Tag) ?? await StageAsync(release);

            Console.WriteLine("Applying update (your settings, models and engines are kept)...");
            ApplyOver(root, installDir);

            TryDelete(() => Directory.Delete(stagingRoot, true));
            TryDelete(() => File.Delete(updateErrorFile));
            Console.WriteLine($"Update to v{release.Tag} complete.");
        }
    }
    catch (Exception ex)
    {
        // The staged files are kept, so the next attempt doesn't download again.
        TryDelete(() => File.WriteAllText(updateErrorFile, ex.Message));
        Console.WriteLine($"Updater error: {ex.Message}");
        if (!noRelaunch)
        {
            RelaunchApp();
        }
        return 1;
    }

    if (!noRelaunch)
    {
        RelaunchApp();
    }
    return 0;
}

// Downloads and unpacks the release into update-staging/, marking it complete only at the end.
// Returns the unpacked folder to copy over the install.
async Task<string> StageAsync(Release release)
{
    TryDelete(() => Directory.Delete(stagingRoot, true));
    string work = Path.Combine(stagingRoot, "download");
    string staging = Path.Combine(stagingRoot, "tree");
    Directory.CreateDirectory(work);

    // Linux: the tarball (…-linux-x64.tar.gz), which keeps the executables' modes. Windows: the zip.
    var asset = (isWinRid
            ? release.Assets.FirstOrDefault(a =>
                a.Name.Contains("full-package-", StringComparison.OrdinalIgnoreCase) &&
                a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            : release.Assets.FirstOrDefault(a => a.Name.EndsWith($"-{platformRid}.tar.gz", StringComparison.Ordinal)))
        ?? throw new InvalidOperationException("No full-package asset found on the latest release.");
    string archive = Path.Combine(work, asset.Name);
    await DownloadWithProgress(asset, archive);

    Console.WriteLine("Extracting...");
    Directory.CreateDirectory(staging);
    if (isWinRid)
    {
        ZipFile.ExtractToDirectory(archive, staging, overwriteFiles: true);
    }
    else
    {
        using var file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        TarFile.ExtractToDirectory(gzip, staging, overwriteFiles: true);
    }
    TryDelete(() => Directory.Delete(work, true));

    string sourceRoot = FindVersionedRoot(staging);
    File.WriteAllText(stagingMarker, JsonSerializer.Serialize(new
    {
        tag = release.Tag,
        root = Path.GetRelativePath(stagingRoot, sourceRoot),
    }));
    return sourceRoot;
}

// The staged update for this release, if one finished unpacking.
string? ReadStaged(string tag)
{
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(stagingMarker));
        var r = doc.RootElement;
        string root = Path.Combine(stagingRoot, r.GetProperty("root").GetString() ?? "");
        return r.GetProperty("tag").GetString() == tag && Directory.Exists(root) ? root : null;
    }
    catch
    {
        return null;
    }
}

async Task DownloadWithProgress(Asset asset, string dest)
{
    double last = -10;
    Console.WriteLine($"Downloading {asset.Name}...");
    await DownloadFileAsync(asset.Url, dest, p =>
    {
        if (p >= last + 5)
        {
            Console.WriteLine($"  {asset.Name}: {p}%");
            last = p;
        }
    });
}

// The full package's root is the versioned folder.
string FindVersionedRoot(string staging)
{
    var dir = Directory.GetDirectories(staging)
        .FirstOrDefault(d => Path.GetFileName(d).StartsWith($"{AppName}-v", StringComparison.OrdinalIgnoreCase));
    return dir ?? staging;
}

// ---- apply ---------------------------------------------------------------------------------

// Copy the extracted tree over the install, then remove files the previous version shipped that the
// new one doesn't. user_preserve paths from the local manifest are never overwritten or removed.
void ApplyOver(string sourceRoot, string targetRoot)
{
    string targetManifest = Path.Combine(targetRoot, "manifest.json");
    var preserve = ReadStringSet(targetManifest, "user_preserve");
    // Read before the copy replaces manifest.json.
    var oldFiles = ReadStringSet(targetManifest, "files");
    // Kept for --install/--auto: a pack whose governing dep didn't change needs no new download.
    TryDelete(() => File.Copy(targetManifest, Path.Combine(targetRoot, "manifest.prev.json"), true));

    // Self-update: a running exe can't be overwritten, but it can be renamed out of the way first.
    string ownExe = Environment.ProcessPath ?? "";
    string ownName = string.IsNullOrEmpty(ownExe) ? "" : Path.GetFileName(ownExe);
    string newUpdater = Path.Combine(sourceRoot, ownName);

    EnsureReplaceable(sourceRoot, targetRoot, preserve, ownName);

    if (!string.IsNullOrEmpty(ownExe) && File.Exists(newUpdater) &&
        Path.GetFullPath(ownExe).Equals(Path.GetFullPath(Path.Combine(targetRoot, ownName)), StringComparison.OrdinalIgnoreCase))
    {
        string old = ownExe + ".old";
        TryDelete(() => File.Delete(old));
        TryDelete(() => File.Move(ownExe, old));
    }

    CopyTree(sourceRoot, targetRoot, sourceRoot, preserve);
    RemoveStale(sourceRoot, targetRoot, oldFiles, preserve);
}

// Fails before anything is changed when a file the update replaces is in use (another program has it
// open), so a failed install leaves the old version intact instead of half-updated.
static void EnsureReplaceable(string sourceRoot, string targetRoot, HashSet<string> preserve, string ownName)
{
    foreach (var file in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
    {
        string rel = NormalizeRel(Path.GetRelativePath(sourceRoot, file));
        string dst = Path.Combine(targetRoot, rel);
        if (IsPreserved(rel, preserve) || rel.Equals(ownName, StringComparison.OrdinalIgnoreCase) || !File.Exists(dst))
        {
            continue;
        }
        try
        {
            using var _ = new FileStream(dst, FileMode.Open, FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{rel} is in use by another program. Close it and try again.", e);
        }
    }
}

void CopyTree(string srcDir, string dstDir, string sourceRoot, HashSet<string> preserve)
{
    Directory.CreateDirectory(dstDir);

    foreach (var file in Directory.GetFiles(srcDir))
    {
        string rel = NormalizeRel(Path.GetRelativePath(sourceRoot, file));
        if (IsPreserved(rel, preserve))
        {
            continue;
        }
        string dst = Path.Combine(dstDir, Path.GetFileName(file));
        TryDelete(() => { if (File.Exists(dst)) File.SetAttributes(dst, FileAttributes.Normal); });
        File.Copy(file, dst, true);
    }

    foreach (var sub in Directory.GetDirectories(srcDir))
    {
        string rel = NormalizeRel(Path.GetRelativePath(sourceRoot, sub));
        if (IsPreserved(rel, preserve))
        {
            continue;
        }
        CopyTree(sub, Path.Combine(dstDir, Path.GetFileName(sub)), sourceRoot, preserve);
    }
}

// Only files the old manifest lists are candidates, so anything the user added is left alone.
static void RemoveStale(string sourceRoot, string targetRoot, HashSet<string> oldFiles, HashSet<string> preserve)
{
    foreach (var rel in oldFiles)
    {
        if (IsPreserved(rel, preserve) || File.Exists(Path.Combine(sourceRoot, rel)))
        {
            continue;
        }
        string dst = Path.Combine(targetRoot, rel);
        TryDelete(() => File.Delete(dst));
        // Drop folders the removal left empty, up to the install root.
        for (var dir = Path.GetDirectoryName(dst);
             dir != null && !Path.GetFullPath(dir).Equals(Path.GetFullPath(targetRoot), StringComparison.OrdinalIgnoreCase);
             dir = Path.GetDirectoryName(dir))
        {
            if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any())
            {
                break;
            }
            TryDelete(() => Directory.Delete(dir));
        }
    }
}

static bool IsPreserved(string rel, HashSet<string> preserve)
{
    foreach (var p in preserve)
    {
        if (rel.Equals(p, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
    }
    return false;
}

static string NormalizeRel(string rel) => rel.Replace('\\', '/');

// ---- helpers -------------------------------------------------------------------------------

static string ReadManifestString(string manifestPath, string key, string fallback)
{
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString();
            if (!string.IsNullOrEmpty(s)) return s;
        }
    }
    catch { /* missing/unreadable manifest -> fallback */ }
    return fallback;
}

static HashSet<string> ReadStringSet(string manifestPath, string key)
{
    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (doc.RootElement.TryGetProperty(key, out var arr))
        {
            foreach (var e in arr.EnumerateArray())
            {
                var v = e.GetString();
                if (!string.IsNullOrEmpty(v)) set.Add(NormalizeRel(v));
            }
        }
    }
    catch { /* unreadable -> empty: nothing preserved or pruned */ }
    return set;
}

string ReadLocalVersion()
{
    string path = Path.Combine(installDir, "version.txt");
    return File.Exists(path) ? File.ReadAllText(path).Trim() : "0.0.0";
}

// Release lookups stay off GitHub's REST API where they can: without a token it allows 60 requests
// an hour per IP address (shared by everyone behind one connection), and the update check used to
// spend one on every run. Release files download from github.com/<repo>/releases/download/<tag>/<name>,
// which that limit doesn't cover. MANGAJANAI_UPDATE_URL still reads a GitHub-style release JSON.
string ReleaseDownloadUrl(string tag, string name) => $"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(name)}";

// The newest release's tag, from github.com's /releases/latest redirect to .../releases/tag/<tag>.
async Task<string> GetLatestTagAsync()
{
    if (updateUrl is not null)
    {
        return (await GetReleaseAsync(updateUrl)).Tag;
    }
    using var client = NewClient(redirects: false);
    var url = new Uri($"https://github.com/{Repo}/releases/latest");
    for (int hop = 0; hop < 5; hop++)
    {
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri next)
        {
            url = next.IsAbsoluteUri ? next : new Uri(url, next);
            const string marker = "/releases/tag/";
            int at = url.AbsolutePath.IndexOf(marker, StringComparison.Ordinal);
            if (at >= 0)
            {
                return Uri.UnescapeDataString(url.AbsolutePath[(at + marker.Length)..].TrimEnd('/'));
            }
            continue;
        }
        response.EnsureSuccessStatusCode();
        break;
    }
    throw new InvalidOperationException("GitHub didn't say which release is the latest.");
}

// The newest release and its files, for an update: the REST API's file list, else (rate limited,
// or no API access) the files an update uses, found by name.
async Task<Release> GetLatestReleaseAsync()
{
    if (updateUrl is not null)
    {
        return await GetReleaseAsync(updateUrl);
    }
    string tag = await GetLatestTagAsync();
    try
    {
        return await GetReleaseAsync($"https://api.github.com/repos/{Repo}/releases/tags/{Uri.EscapeDataString(tag)}");
    }
    catch (HttpRequestException)
    {
        return await ProbeReleaseAsync(tag);
    }
}

// A release's update files by the names deploy.yml publishes them under (the manifests, the Windows
// zip, the Linux tarball), each checked with a HEAD request to its download URL.
async Task<Release> ProbeReleaseAsync(string tag)
{
    using var client = NewClient();
    var assets = new List<Asset>();
    foreach (var name in new[] { "manifest.json", $"manifest-{platformRid}.json", $"MangaJaNaiGUI-full-package-{tag}.zip",
                                 $"MangaJaNaiGUI-v{tag}-{platformRid}.tar.gz" })
    {
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, ReleaseDownloadUrl(tag, name)));
        if (response.IsSuccessStatusCode)
        {
            assets.Add(new Asset(name, ReleaseDownloadUrl(tag, name)));
        }
    }
    return new Release(tag, assets);
}

// Component packs must match this installation's builds, so they come from the installed version's
// release (including prereleases), not the latest one.
string InstalledComponentTag()
{
    string tag = ReadLocalVersion();
    if (string.IsNullOrWhiteSpace(tag) || tag == "0.0.0")
    {
        throw new InvalidOperationException("Cannot select component packs: the installed version is unknown.");
    }
    return tag;
}

// A release file's text, or null when the release doesn't have it (404).
static async Task<string?> GetReleaseFileAsync(HttpClient client, string url)
{
    using var response = await client.GetAsync(url);
    if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
    {
        return null;
    }
    response.EnsureSuccessStatusCode();
    return await response.Content.ReadAsStringAsync();
}

static HttpClient NewClient(bool redirects = true)
{
    var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = redirects });
    client.DefaultRequestHeaders.UserAgent.ParseAdd("MangaJaNaiUpdater");
    return client;
}

async Task<Release> GetReleaseAsync(string url)
{
    using var client = NewClient();
    string json = await client.GetStringAsync(url);
    using var doc = JsonDocument.Parse(json);
    var root = doc.RootElement;
    string tag = root.GetProperty("tag_name").GetString() ?? "";
    var assets = new List<Asset>();
    if (root.TryGetProperty("assets", out var arr))
    {
        foreach (var a in arr.EnumerateArray())
        {
            assets.Add(new Asset(
                a.GetProperty("name").GetString() ?? "",
                a.GetProperty("browser_download_url").GetString() ?? ""));
        }
    }
    return new Release(tag, assets);
}

void RelaunchApp()
{
    string app = Path.Combine(installDir, appExe);
    if (!File.Exists(app))
    {
        return;
    }
    try
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo { FileName = app, UseShellExecute = true, WorkingDirectory = installDir });
        }
        else
        {
            // Shell-exec would hand the binary to xdg-open; start it directly.
            Process.Start(new ProcessStartInfo { FileName = app, UseShellExecute = false, WorkingDirectory = installDir });
        }
    }
    catch (Exception e) { Console.WriteLine($"Could not relaunch {DisplayName}: {e.Message}"); }
}

// Waits until no other process runs from the install folder; false if some still do at the timeout.
bool WaitForInstallProcesses(TimeSpan timeout)
{
    string root = Path.GetFullPath(installDir) + Path.DirectorySeparatorChar;
    int self = Environment.ProcessId;
    var sw = Stopwatch.StartNew();
    while (true)
    {
        bool busy = Process.GetProcesses().Any(p =>
        {
            try
            {
                return p.Id != self && p.MainModule?.FileName is string f &&
                       Path.GetFullPath(f).StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; } // exited, or not ours to inspect
            finally { p.Dispose(); }
        });
        if (!busy)
        {
            return true;
        }
        if (sw.Elapsed >= timeout)
        {
            return false;
        }
        Thread.Sleep(500);
    }
}

static void TryDelete(Action action)
{
    try { action(); } catch { /* best effort */ }
}

// Numeric-dotted semver compare; "3.2.10" > "3.2.9". Non-numeric parts count as 0.
static bool IsNewer(string remote, string local)
{
    int[] R = Parse(remote), L = Parse(local);
    for (int i = 0; i < Math.Max(R.Length, L.Length); i++)
    {
        int r = i < R.Length ? R[i] : 0;
        int l = i < L.Length ? L[i] : 0;
        if (r != l) return r > l;
    }
    return false;

    static int[] Parse(string v)
    {
        var parts = v.TrimStart('v', 'V').Split('.');
        var nums = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            nums[i] = int.TryParse(new string(parts[i].TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0;
        }
        return nums;
    }
}

// ---- component manager ----------------------------------------------------------------------

async Task<PackIndex> GetPackIndexAsync()
{
    if (storeMode)
    {
        return await GetStoreIndexAsync();
    }
    string? local = Environment.GetEnvironmentVariable("MANGAJANAI_PACKS_DIR");
    string json;
    Func<string, string?> urlOf;
    if (!string.IsNullOrEmpty(local))
    {
        string localIndex = Path.Combine(local, isWinRid ? "packs.json" : $"packs-{platformRid}.json");
        json = File.ReadAllText(File.Exists(localIndex) ? localIndex : Path.Combine(local, "packs.json"));
        var assets = Directory.GetFiles(local, "component-*.7z")
            .Select(f => new Asset(Path.GetFileName(f), f)).ToList();
        urlOf = name => assets.FirstOrDefault(a => a.Name == name)?.Url;
    }
    else
    {
        // From the release's download URLs, not the REST API (see ReleaseDownloadUrl).
        string tag = InstalledComponentTag();
        // packs-linux-x64.json on Linux; its "asset" fields name the component-*-linux-x64.7z files.
        string packsName = isWinRid ? "packs.json" : $"packs-{platformRid}.json";
        using var client = NewClient();
        json = await GetReleaseFileAsync(client, ReleaseDownloadUrl(tag, packsName))
            ?? throw new InvalidOperationException($"Release {tag} publishes no component packs ({packsName} missing).");
        urlOf = name => name.Length > 0 ? ReleaseDownloadUrl(tag, name) : null;
    }

    var packs = new List<Pack>();
    using var doc = JsonDocument.Parse(json);
    foreach (var e in doc.RootElement.GetProperty("packs").EnumerateArray())
    {
        var files = e.GetProperty("files").EnumerateArray()
            .Select(f => f.GetString() ?? "").Where(f => f.Length > 0).ToList();
        string asset = e.GetProperty("asset").GetString() ?? "";
        packs.Add(new Pack(
            e.GetProperty("name").GetString() ?? "",
            asset,
            urlOf(asset),
            e.GetProperty("bytes").GetInt64(),
            files,
            e.TryGetProperty("dep", out var d) ? d.GetString() : null,
            e.TryGetProperty("installed_bytes", out var ib) ? ib.GetInt64() : 0));
    }
    return new PackIndex(
        doc.RootElement.TryGetProperty("package_version", out var v) ? v.GetString() ?? "" : "", packs);
}

// One dependency version out of a manifest's deps (e.g. "inference_runtime", "models"). "" if the
// manifest/key is missing - used to decide whether an already-present pack's content is unchanged.
static string ReadManifestDep(string manifestPath, string depKey)
{
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (doc.RootElement.TryGetProperty("deps", out var deps) &&
            deps.TryGetProperty(depKey, out var v) && v.ValueKind == JsonValueKind.String)
        {
            return v.GetString() ?? "";
        }
    }
    catch { /* missing/unreadable manifest -> "" */ }
    return "";
}

// Does the pack's content on disk actually match the published pack? components.json records only
// what the updater believes it installed; a different upstream build is a different total size, so
// comparing sizes catches a stale runtime the record still calls current.
bool PackContentMatches(Pack pack)
{
    if (pack.InstalledBytes <= 0)
    {
        return true;
    }
    long actual = 0;
    foreach (var f in pack.Files)
    {
        var fi = new FileInfo(Path.Combine(installDir, f));
        if (!fi.Exists)
        {
            return false;
        }
        actual += fi.Length;
    }
    if (actual != pack.InstalledBytes)
    {
        Console.WriteLine($"{pack.Name}: on-disk content does not match the published pack " +
                          $"({actual:N0} vs {pack.InstalledBytes:N0} bytes); reinstalling.");
        return false;
    }
    return true;
}

// Installed state: components.json, else inferred from what's on disk. In store mode: the packs the
// store holds for this install.
Dictionary<string, string> ReadInstalledComponents(PackIndex index)
{
    if (storeMode)
    {
        return ReadStoreInstalled();
    }
    return ReadPrivateComponents(index);
}

Dictionary<string, string> ReadPrivateComponents(PackIndex index)
{
    // a file without "installed" (a decline only) records nothing: inferred, as without one
    if (ComponentsFile.ReadInstalled(ComponentsFile.TryRead(ComponentsFile.PathIn(installDir))) is { } recorded)
    {
        return recorded;
    }
    var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var pack in index.Packs)
    {
        if (pack.Files.Count > 0 && pack.Files.All(f => File.Exists(Path.Combine(installDir, f))))
        {
            installed[pack.Name] = "(found on disk)";
        }
    }
    return installed;
}

void WriteInstalledComponents(Dictionary<string, string> installed, Dictionary<string, List<string>>? files = null)
{
    files ??= ReadPackFiles();
    // Only installed packs keep a file record.
    foreach (var name in files.Keys.Where(k => !installed.ContainsKey(k)).ToList())
    {
        files.Remove(name);
    }
    File.WriteAllText(ComponentsFile.PathIn(installDir), ComponentsFile.Write(installed, files, ReadDeclined()));
}

// The components the user turned down (only "tensorrt" so far), with this run's change.
HashSet<string> ReadDeclined() =>
    TensorRtChoice.WithTensorRt(ComponentsFile.ReadDeclined(ComponentsFile.TryRead(ComponentsFile.PathIn(installDir))),
                                tensorRtDeclineChange);

// Declines TensorRT (true), or takes that back (false), from now on; null changes nothing. Written at
// once, before any download, so it holds if one fails. The rest of the file is kept as it is: a tree
// without one (no packs installed into the folder: a store install, or none yet) gets the mark alone,
// so its packs are still found as before.
void SetTensorRtDeclined(bool? change)
{
    if (change is null)
    {
        return;
    }
    tensorRtDeclineChange = change;
    var path = ComponentsFile.PathIn(installDir);
    if (ComponentsFile.WithTensorRtChange(ComponentsFile.TryRead(path), change) is string text)
    {
        File.WriteAllText(path, text);
    }
}

// Whether CUDA needs TensorRT on this PC, so it can't be turned down (TensorRtChoice.Required).
static bool TensorRtRequired((bool HasNvidia, string Sm, string GpuName, string TooOld, bool Native) gpu) =>
    TensorRtChoice.Required(OperatingSystem.IsWindows(), gpu.HasNvidia, gpu.Native);

bool TensorRtDeclined(Dictionary<string, string> installed, bool tensorRtRequired) =>
    TensorRtChoice.Declined(ReadDeclined(), installed, tensorRtRequired);

// --decline tensorrt: only the mark (the Inno installer runs it when its TensorRT box is unticked).
// Not where CUDA needs TensorRT: there it can't be turned down.
int Decline(string name)
{
    if (!name.Equals(TensorRtChoice.Alias, StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine("--decline takes: tensorrt");
        return 2;
    }
    if (TensorRtChoice.DeclineChange(TensorRtRequired(DetectGpu())) is not bool change)
    {
        Console.WriteLine(TensorRtRequiredText);
        return 0;
    }
    SetTensorRtDeclined(change);
    Console.WriteLine("TensorRT declined: it isn't installed automatically. Install it later from App Settings > Components.");
    return 0;
}

// --auto's --include / --exclude with the "tensorrt" alias expanded and the declined mark applied
// (TensorRtChoice.AutoChoices).
// native: TensorRT is off by default here (DetectGpu's Native).
(HashSet<string> Include, HashSet<string> Exclude) AutoChoices(PackIndex index, List<string> rec, Dictionary<string, string> installed, bool tensorRtRequired,
                                                               bool native) =>
    TensorRtChoice.AutoChoices(autoInclude, autoExclude, index.Packs.Select(p => p.Name), rec, installed, ReadDeclined(), tensorRtRequired, native);

// TensorRT is off (TensorRtChoice.Off): declined, or off by default on a GPU that runs the built-in
// CUDA kernels (native: RTX 30 series and newer), while its runtime isn't installed.
bool TensorRtOff(Dictionary<string, string> installed, bool tensorRtRequired, bool native) =>
    TensorRtChoice.Off(ReadDeclined(), installed, tensorRtRequired, native);

// A hardware-matched TensorRT pack that is off by default here: TensorRT isn't installed and a GPU runs
// the built-in CUDA kernels. Not recommended (so the app doesn't pre-check it), but optional.
static bool OptionalPack(string name, Dictionary<string, string> installed, List<string> rec, bool native) =>
    native && rec.Contains(name) && TensorRtChoice.Group(name) && !installed.ContainsKey("trt-runtime");

// The files each installed pack put on disk (components.json "files"), so a reinstall can delete the
// ones its new version no longer has (a renamed or dropped model) and a removal finds them all. Packs
// installed before this record existed have none: RetiredFiles covers what they can leave behind.
Dictionary<string, List<string>> ReadPackFiles()
{
    var files = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    string path = Path.Combine(installDir, "components.json");
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.TryGetProperty("files", out var f))
        {
            foreach (var e in f.EnumerateObject())
            {
                files[e.Name] = e.Value.EnumerateArray().Select(v => v.GetString() ?? "").Where(s => s != "").ToList();
            }
        }
    }
    catch { /* no record yet */ }
    return files;
}

// Delete install-relative files, never anything outside the install folder. Returns how many went.
int DeleteInstallFiles(IEnumerable<string> relPaths)
{
    int gone = 0;
    string root = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    foreach (var rel in relPaths)
    {
        string abs = Path.GetFullPath(Path.Combine(installDir, rel));
        if (abs.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(abs))
        {
            TryDelete(() => { File.SetAttributes(abs, FileAttributes.Normal); File.Delete(abs); });
            gone++;
        }
    }
    return gone;
}

// Model files the 2.0 prereleases shipped under names that have since changed (every model is now
// named for its ONNX precision), from installs made before packs recorded their files. Deleted when
// no installed pack lists them: the three DAT2/HAT "_bf16" names are real bf16 models again in the
// models-illustrationjanai-bf16 pack, so they stay where that pack is installed.
static string[] RetiredFiles() =>
[
    "models/2x_MangaJaNai_1200p_V1_ESRGAN_70k.onnx",
    "models/2x_MangaJaNai_1300p_V1_ESRGAN_75k.onnx",
    "models/2x_MangaJaNai_1400p_V1_ESRGAN_70k.onnx",
    "models/2x_MangaJaNai_1500p_V1_ESRGAN_90k.onnx",
    "models/2x_MangaJaNai_1600p_V1_ESRGAN_90k.onnx",
    "models/2x_MangaJaNai_1920p_V1_ESRGAN_70k.onnx",
    "models/2x_MangaJaNai_2048p_V1_ESRGAN_95k.onnx",
    "models/4x_MangaJaNai_1200p_V1_ESRGAN_70k.onnx",
    "models/4x_MangaJaNai_1300p_V1_ESRGAN_75k.onnx",
    "models/4x_MangaJaNai_1400p_V1_ESRGAN_105k.onnx",
    "models/4x_MangaJaNai_1500p_V1_ESRGAN_105k.onnx",
    "models/4x_MangaJaNai_1600p_V1_ESRGAN_70k.onnx",
    "models/4x_MangaJaNai_1920p_V1_ESRGAN_105k.onnx",
    "models/4x_MangaJaNai_2048p_V1_ESRGAN_70k.onnx",
    "models/4x_IllustrationJaNai_V3denoise_FDAT_XL_32k_bf16.onnx",
    "models/4x_IllustrationJaNai_V3detail_FDAT_XL_27k_bf16.onnx",
    "models/4x_IllustrationJaNai_V3denoise_DAT2_27k_bf16.onnx",
    "models/4x_IllustrationJaNai_V3detail_DAT2_28k_bf16.onnx",
    "models/4x_IllustrationJaNai_V3detail_HAT_L_28k_bf16.onnx",
];

int DeleteRetiredFiles(PackIndex index)
{
    var installed = ReadInstalledComponents(index);
    var listed = index.Packs.Where(p => installed.ContainsKey(p.Name))
        .SelectMany(p => p.Files).Select(f => f.Replace('\\', '/'))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    int gone = DeleteInstallFiles(RetiredFiles().Where(f => !listed.Contains(f)));
    if (gone > 0)
    {
        Console.WriteLine($"Removed {gone} model file(s) from an earlier version that were renamed since.");
    }
    return gone;
}

string? PackVersionMismatch(PackIndex index)
{
    string localVersion = ReadLocalVersion();
    return localVersion != "" && index.PackageVersion != "" && localVersion != index.PackageVersion
        ? $"This installation is v{localVersion} but the published packs are for v{index.PackageVersion}."
        : null;
}

// NVIDIA detection via NVML (ships with the driver); its absence means a non-NVIDIA GPU, which runs
// the built-in DirectML engine and needs no TensorRT packs. Every NVIDIA GPU TensorRT can run on is
// reported: NVML enumerates in PCI order while CUDA picks the fastest GPU first, so recommending only
// device 0 can leave the GPU TensorRT builds on without its builder kernels on multi-GPU systems.
// GPUs too old for TensorRT (below compute capability 7.5, GpuSupport) count as no NVIDIA GPU, and are
// reported apart (TooOld) so the app and the installer can say why they get DirectML. Native: one of
// the GPUs runs CUDA on the core's built-in kernels without TensorRT (compute capability 8.0+, GeForce
// RTX 30 and newer); otherwise CUDA needs TensorRT.
static (bool HasNvidia, string Sm, string GpuName, string TooOld, bool Native) DetectGpu()
{
    var gpus = TestGpus() ?? NvidiaGpus();
    var (hasNvidia, sm, name, tooOld) = GpuSupport.Summarize(gpus);
    return (hasNvidia, sm, name, tooOld, GpuSupport.HasNativeGpu(gpus));
}

static List<GpuSupport.NvidiaGpu> NvidiaGpus()
{
    var gpus = new List<GpuSupport.NvidiaGpu>();
    try
    {
        if (Nvml.nvmlInit_v2() != 0)
        {
            return gpus;
        }
        try
        {
            if (Nvml.nvmlDeviceGetCount_v2(out uint count) != 0 || count == 0)
            {
                return gpus;
            }
            for (uint i = 0; i < count; i++)
            {
                if (Nvml.nvmlDeviceGetHandleByIndex_v2(i, out var dev) != 0)
                {
                    continue;
                }
                Nvml.nvmlDeviceGetCudaComputeCapability(dev, out int major, out int minor);
                var name = new byte[96];
                Nvml.nvmlDeviceGetName(dev, name, (uint)name.Length);
                gpus.Add(new(System.Text.Encoding.ASCII.GetString(name).TrimEnd('\0'), major, minor));
            }
        }
        finally { Nvml.nvmlShutdown(); }
    }
    catch
    {
        // no NVML (no NVIDIA driver): no NVIDIA GPU
    }
    return gpus;
}

// MANGAJANAI_TEST_GPUS (see the top), or null to ask NVML.
static List<GpuSupport.NvidiaGpu>? TestGpus()
{
    if (Environment.GetEnvironmentVariable("MANGAJANAI_TEST_GPUS") is not { Length: > 0 } spec)
    {
        return null;
    }
    var gpus = new List<GpuSupport.NvidiaGpu>();
    foreach (var part in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        int colon = part.LastIndexOf(':');
        if (colon > 0 && GpuSupport.ParseComputeCapability(part[(colon + 1)..]) is { } cc)
        {
            gpus.Add(new(part[..colon], cc.Major, cc.Minor));
        }
    }
    return gpus;
}

// The models every install needs, plus the TensorRT runtime and the builder pack for each NVIDIA GPU
// generation TensorRT runs on (sm: DetectGpu's, without the GPUs too old for it; the exact pack if
// published, else the PTX fallback for a newer generation), plus trt-rtx when a GPU is one
// TensorRT-RTX is the default for (TrtRtxDefault). The TensorRT runtime stays: TensorRT-RTX runs on
// its CUDA runtime and falls back to TensorRT. Elsewhere trt-rtx is the user's to install (App
// Settings > Components); once installed, PreselectPack keeps it in --auto, which refreshes it when
// its dep (aji) moves. Since --auto installs what's recommended, an update brings trt-rtx to an
// existing install on such a GPU too. The TensorRT packs stay recommended when TensorRT is declined;
// --auto just leaves them out. On a GPU that runs the built-in CUDA kernels (native) TensorRT is off by
// default: --auto leaves its packs out until it's installed, and --components --json calls them
// optional rather than recommended.
List<string> RecommendedPacks(PackIndex index, bool hasNvidia, string sm)
{
    // The models every machine needs; the DAT2/HAT variant packs (-bf16, -fp32) are chosen below.
    var rec = index.Packs.Where(p => p.Name.StartsWith("models-", StringComparison.Ordinal) && !IsModelVariantPack(p.Name))
        .Select(p => p.Name).ToList();
    var sms = sm.Split(", ", StringSplitOptions.RemoveEmptyEntries);
    // Exactly one DAT2/HAT variant per machine, so the model list only offers the one to use: bf16 where
    // an NVIDIA GPU runs it (compute capability 8.0+, on TensorRT and TensorRT-RTX), else fp32, which
    // DirectML and older NVIDIA GPUs run. (Switching such a machine to DirectML asks for the fp32 pack.)
    var variant = hasNvidia && sms.Any(s => SmNumber(s) >= 80) ? "models-illustrationjanai-bf16" : "models-illustrationjanai-fp32";
    if (index.Packs.Any(p => p.Name == variant))
    {
        rec.Add(variant);
    }
    if (hasNvidia)
    {
        rec.Add("trt-runtime");
        rec.AddRange(GpuSupport.BuilderPacks(index.Packs.Select(p => p.Name), sm).Where(p => !rec.Contains(p)));
        if (sms.Any(TrtRtxDefault) && index.Packs.Any(p => p.Name == "trt-rtx"))
        {
            rec.Add("trt-rtx");
        }
    }
    return rec;
}

// Whether TensorRT-RTX is the default on a GPU ("sm86"): the GPUs TensorRT-RTX 1.7 supports, Turing
// (7.5), consumer Ampere (8.6), Ada (8.9) and Blackwell (12.x). On Turing it lacks FP32 GEMMs and 3D
// convolutions, but no default model needs them (MangaJaNai ESRGAN is convolutions only, and the
// IllustrationJaNai FDAT and SPAN models run their matrix multiplies in fp16); the fp32 DAT2 and HAT
// models fall back to TensorRT per model there. Data-center 8.0, 9.0 and 10.0 aren't supported.
static bool IsModelVariantPack(string name) =>
    name.EndsWith("-bf16", StringComparison.Ordinal) || name.EndsWith("-fp32", StringComparison.Ordinal);

// "sm86" -> 86, "sm120" -> 120 (major * 10 + minor); 0 if it isn't one.
static int SmNumber(string sm) =>
    sm.StartsWith("sm", StringComparison.Ordinal) && int.TryParse(sm[2..], out int cc) ? cc : 0;

static bool TrtRtxDefault(string sm)
{
    if (!sm.StartsWith("sm", StringComparison.Ordinal) || !int.TryParse(sm[2..], out int cc) || cc < 10)
    {
        return false;
    }
    return GpuSupport.TensorRtRtxDefault(cc / 10, cc % 10);
}

// Installed, or recommended (a TensorRT pack only while TensorRT isn't off: TensorRtOff).
bool PreselectPack(Pack pack, Dictionary<string, string> installed, List<string> rec, bool trtOff) =>
    TensorRtChoice.Preselect(pack.Name, installed, rec, trtOff);

async Task ComponentsAsync(PackIndex? prefetched, bool json = false, TextWriter? jsonOut = null, StringWriter? notes = null)
{
    var index = prefetched ?? await GetPackIndexAsync();
    var installed = ReadInstalledComponents(index);
    var detected = DetectGpu();
    var (hasNvidia, sm, gpu, tooOld, native) = detected;
    var rec = RecommendedPacks(index, hasNvidia, sm);
    bool trtDeclined = TensorRtDeclined(installed, TensorRtRequired(detected));
    bool trtOff = TensorRtOff(installed, TensorRtRequired(detected), native);
    if (json)
    {
        // consumed by the in-app component manager; keep keys stable. gpu.nvidia, sm and name are the
        // NVIDIA GPUs TensorRT runs on; unsupported names the ones too old for it ("" if none);
        // gpu.native: one of them runs CUDA without TensorRT. declined: the components the user
        // turned down ("tensorrt"), and per pack, a recommended pack --auto leaves out for that. Per
        // pack, optional: matched to these GPUs but off by default (TensorRT where gpu.native, until
        // it's installed), so not recommended.
        (jsonOut ?? Console.Out).WriteLine(JsonSerializer.Serialize(new
        {
            package_version = index.PackageVersion,
            version_mismatch = PackVersionMismatch(index),
            gpu = new { nvidia = hasNvidia, sm, name = gpu, unsupported = tooOld, native },
            declined = ReadDeclined().Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            packs = index.Packs.Select(p => new
            {
                name = p.Name,
                bytes = p.Bytes,
                installed = installed.ContainsKey(p.Name),
                recommended = rec.Contains(p.Name) && !OptionalPack(p.Name, installed, rec, native),
                optional = OptionalPack(p.Name, installed, rec, native),
                preselect = PreselectPack(p, installed, rec, trtOff),
                declined = TensorRtChoice.Group(p.Name) && trtDeclined && !installed.ContainsKey(p.Name) && rec.Contains(p.Name),
            }),
            // what the updater said while gathering this, one line each; empty when all went well
            notes = (notes?.ToString() ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        }));
        return;
    }
    if (PackVersionMismatch(index) is string warn)
    {
        Console.WriteLine(warn);
        Console.WriteLine();
    }
    Console.WriteLine(hasNvidia
        ? $"GPU: {gpu} ({sm}) - CUDA, " + (native
            ? "TensorRT optional and off by default (only needed for custom models the built-in CUDA kernels can't run)"
            : OperatingSystem.IsWindows() ? "needs TensorRT on this GPU (without it, DirectML)" : "needs TensorRT on this GPU")
        : tooOld != ""
            ? OperatingSystem.IsWindows()
                ? $"GPU: {tooOld} - too old for TensorRT (needs an RTX 20 / GTX 16 series or newer); using the built-in DirectML engine"
                : $"GPU: {tooOld} - too old for TensorRT (needs an RTX 20 / GTX 16 series or newer), which MangaJaNai GUI on Linux needs"
            : OperatingSystem.IsWindows()
                ? "GPU: no NVIDIA device detected - using the built-in DirectML engine (no TensorRT components needed)"
                : "GPU: no NVIDIA device detected - MangaJaNai GUI on Linux needs an NVIDIA GPU and driver");
    if (hasNvidia && tooOld != "")
    {
        Console.WriteLine($"     {tooOld} - too old for TensorRT (needs an RTX 20 / GTX 16 series or newer), left out");
    }
    if (hasNvidia && trtDeclined)
    {
        Console.WriteLine("TensorRT: not selected - install it in App Settings > Components");
    }
    Console.WriteLine($"Packs for this GPU: {string.Join(", ", rec)}");
    Console.WriteLine();
    foreach (var pack in index.Packs)
    {
        // TensorRT is optional on a GPU that runs the built-in CUDA kernels (RTX 30 and newer)
        string state = installed.ContainsKey(pack.Name) ? "installed"
            : rec.Contains(pack.Name) && TensorRtChoice.Group(pack.Name) && trtDeclined
                ? (native ? "optional, not selected" : "recommended, not selected")
            : OptionalPack(pack.Name, installed, rec, native) ? "optional"
            : rec.Contains(pack.Name) ? "RECOMMENDED" : "available";
        Console.WriteLine($"  {pack.Name,-26} {pack.Bytes / 1048576,6} MB  {state}");
    }
}

async Task<int> InstallComponentAsync(string name)
{
    if (string.IsNullOrEmpty(name))
    {
        Console.WriteLine("--install needs a pack name (see --components)");
        return 2;
    }
    var index = await GetPackIndexAsync();
    if (mode == "--install" && index.Packs.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
    {
        // installing TensorRT on purpose takes back a decline (--auto's own installs and refreshes
        // of installed packs don't)
        SetTensorRtDeclined(TensorRtChoice.InstallChange(name));
    }
    if (storeMode)
    {
        var p = index.Packs.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (p is null)
        {
            Console.WriteLine($"Unknown pack '{name}'. Available: {string.Join(", ", index.Packs.Select(p => p.Name))}");
            return 2;
        }
        var want = StoreWanted(index);
        want.Add(p.Name);
        return StoreEnsure(index, want);
    }
    var pack = index.Packs.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    if (pack is null)
    {
        Console.WriteLine($"Unknown pack '{name}'. Available: {string.Join(", ", index.Packs.Select(p => p.Name))}");
        return 2;
    }
    if (pack.Url is null)
    {
        Console.WriteLine($"Pack '{name}' has no downloadable asset on the installed version's release.");
        return 1;
    }
    if (PackVersionMismatch(index) is string warn)
    {
        // a pack from a different release can mismatch the installed builds
        Console.WriteLine(warn);
        Console.WriteLine("Update first (MangaJaNaiUpdater --apply), then install components.");
        return 1;
    }

    // Skip the (large) download when the identical content is already on disk: every file is present,
    // the total size matches the index, AND the dep that governs it is unchanged - vs. the pre-update
    // manifest snapshot or vs. the dep version components.json recorded on a prior install.
    string target = pack.Dep is null ? "" : ReadManifestDep(localManifest, pack.Dep);
    bool filesPresent = pack.Files.Count > 0 && pack.Files.All(f => File.Exists(Path.Combine(installDir, f)));
    if (filesPresent && target != "" && PackContentMatches(pack))
    {
        string prev = pack.Dep is null ? "" : ReadManifestDep(Path.Combine(installDir, "manifest.prev.json"), pack.Dep);
        var current = ReadInstalledComponents(index);
        current.TryGetValue(pack.Name, out var recorded);
        if (prev == target || recorded == target)
        {
            current[pack.Name] = target;
            var recordedFiles = ReadPackFiles();
            recordedFiles[pack.Name] = pack.Files.ToList();
            WriteInstalledComponents(current, recordedFiles);
            Console.WriteLine($"{pack.Name} already up to date ({target}); skipping download.");
            return 0;
        }
    }

    string work = Path.Combine(Path.GetTempPath(), "mangajanai-packs");
    Directory.CreateDirectory(work);
    string archive = Path.Combine(work, pack.Asset);
    if (pack.Url.Contains("://"))
    {
        await DownloadWithProgress(new Asset(pack.Asset, pack.Url), archive);
    }
    else
    {
        File.Copy(pack.Url, archive, true); // MANGAJANAI_PACKS_DIR dev path
    }
    Console.WriteLine($"Installing {pack.Name}...");
    ExtractPack(archive, installDir);
    TryDelete(() => File.Delete(archive));

    var installed = ReadInstalledComponents(index);
    // Record the dep version (not the package version) so a later reinstall can tell whether this
    // pack's content actually changed; fall back to the package version for an untagged pack.
    installed[pack.Name] = target != "" ? target : index.PackageVersion;
    // Files the previous version of this pack had and this one doesn't (a renamed or dropped model).
    var files = ReadPackFiles();
    if (files.TryGetValue(pack.Name, out var previous))
    {
        var now = pack.Files.Select(f => f.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int stale = DeleteInstallFiles(previous.Where(f => !now.Contains(f.Replace('\\', '/'))));
        if (stale > 0)
        {
            Console.WriteLine($"Removed {stale} file(s) the previous {pack.Name} had.");
        }
    }
    files[pack.Name] = pack.Files.ToList();
    WriteInstalledComponents(installed, files);
    Console.WriteLine($"{pack.Name} installed.");
    return 0;
}

int RemoveComponent(string name)
{
    var index = GetPackIndexAsync().GetAwaiter().GetResult();
    var pack = index.Packs.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    if (pack is null)
    {
        Console.WriteLine($"Unknown pack '{name}'. Available: {string.Join(", ", index.Packs.Select(p => p.Name))}");
        return 2;
    }
    if (storeMode)
    {
        var want = StoreWanted(index);
        want.Remove(pack.Name);
        int rc = want.Count == 0 ? StoreUnref() : StoreEnsure(index, want);
        if (rc == 0)
        {
            // removing TensorRT turns it down: the next --auto (an app update) doesn't bring it back
            SetTensorRtDeclined(TensorRtChoice.RemoveChange(pack.Name, TensorRtRequired(DetectGpu())));
            Console.WriteLine($"{pack.Name} removed. Engine caches and models you added are untouched.");
        }
        return rc;
    }
    // The published list plus whatever an earlier version of the pack recorded.
    var recorded = ReadPackFiles().GetValueOrDefault(pack.Name) ?? [];
    int gone = DeleteInstallFiles(pack.Files.Concat(recorded).Distinct(StringComparer.OrdinalIgnoreCase));
    var installed = ReadInstalledComponents(index);
    installed.Remove(pack.Name);
    WriteInstalledComponents(installed);
    SetTensorRtDeclined(TensorRtChoice.RemoveChange(pack.Name, TensorRtRequired(DetectGpu())));
    Console.WriteLine($"{pack.Name} removed ({gone} files). Engine caches and models you added are untouched.");
    return 0;
}

async Task<int> AutoComponentsAsync()
{
    var index = await GetPackIndexAsync();
    var detected = DetectGpu();
    var (hasNvidia, sm, gpu, _, native) = detected;
    bool trtRequired = TensorRtRequired(detected);
    var rec = RecommendedPacks(index, hasNvidia, sm);
    // --exclude tensorrt declines it, --include of it takes that back (before any download). Not
    // where CUDA needs it: say why, as --decline does.
    if (trtRequired && TensorRtChoice.Names(autoExclude))
    {
        Console.WriteLine(TensorRtRequiredText);
    }
    SetTensorRtDeclined(TensorRtChoice.AutoChange(autoInclude, autoExclude, trtRequired));
    var installed = ReadInstalledComponents(index);
    var (include, exclude) = AutoChoices(index, rec, installed, trtRequired, native);
    bool trtOff = TensorRtOff(installed, trtRequired, native);
    if (hasNvidia && !include.Contains("trt-runtime") && TensorRtDeclined(installed, trtRequired))
    {
        Console.WriteLine("TensorRT: not selected, so it isn't installed.");
    }
    else if (hasNvidia && !include.Contains("trt-runtime") && trtOff)
    {
        Console.WriteLine("TensorRT: optional on this GPU and off by default (only needed for custom models the built-in " +
                          "CUDA kernels can't run), so it isn't installed. Install it from App Settings > Components.");
    }
    if (storeMode)
    {
        var own = ReadOwnRef();
        var have = StoreInstalled(own);
        var want = StoreWanted(index);
        // aji-runtime ensure installs exactly `want`, at this release's versions: the installed packs
        // stay in it (and are updated), the recommended and included ones join, minus the excluded
        // ones that aren't installed. --exclude tensorrt drops the TensorRT packs even when they're
        // installed, which frees them from the store.
        if (TensorRtChoice.Names(autoExclude) && !trtRequired)
        {
            var dropped = want.Where(TensorRtChoice.Group).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (dropped.Count > 0)
            {
                Console.WriteLine($"TensorRT: excluded, so its installed packs are removed: {string.Join(", ", dropped)}");
                want.ExceptWith(dropped);
            }
        }
        want.UnionWith(rec.Concat(include).Where(p => !exclude.Contains(p) && index.Packs.Any(x => x.Name.Equals(p, StringComparison.OrdinalIgnoreCase))));
        // The ref records the packs of the runtime release the last ensure installed from, and that
        // ensure's app version: after an update (which may pin a newer runtime release), ensure again.
        // A ref naming another path isn't this copy's (ReadOwnRef): another copy's, or this install's
        // from before it was moved or renamed (dead: the next cleanup by any app frees its packs), so
        // ensure again to write one for this copy. A zip copy still on the plain id (from before refs
        // were per copy) ensures again too, which moves it to its own id.
        bool complete = own is not null && !(zipCopy && own.RefId == StoreAppId) &&
                        want.All(have.ContainsKey) && have.Keys.All(want.Contains) &&
                        own.AppVersion == ReadLocalVersion();
        int rc = complete && !PrivatePackFilesLeft(index) ? 0 : StoreEnsure(index, want);
        DeleteRetiredFiles(index);
        if (rc == 0 && complete)
        {
            Console.WriteLine("Everything the detected hardware needs is already installed.");
        }
        return rc;
    }
    if (TensorRtChoice.Names(autoExclude) && !trtRequired && installed.Keys.Where(TensorRtChoice.Group).ToList() is { Count: > 0 } kept)
    {
        Console.WriteLine($"TensorRT: excluded; its installed packs are kept but not updated ({string.Join(", ", kept.Order(StringComparer.OrdinalIgnoreCase))}). " +
                          "Remove them in App Settings > Components.");
    }
    // "Needs installing" is not just "absent": a recorded pack is stale when the dep that governs it
    // moved (a TensorRT or model bump) or its files on disk are not this pack's content.
    var missing = index.Packs
        .Where(p => (PreselectPack(p, installed, rec, trtOff) || include.Contains(p.Name)) && !exclude.Contains(p.Name))
        .Where(p => !installed.TryGetValue(p.Name, out var recorded) ||
                    (p.Dep is not null && ReadManifestDep(localManifest, p.Dep) is string t && t != "" && recorded != t) ||
                    !PackContentMatches(p))
        .Select(p => p.Name).ToList();
    if (missing.Count == 0)
    {
        DeleteRetiredFiles(index);
        Console.WriteLine("Everything the detected hardware needs is already installed.");
        await ComponentsAsync(index, false);
        return 0;
    }
    Console.WriteLine($"Installing for {(hasNvidia ? gpu : "this GPU")}: {string.Join(", ", missing)}");
    foreach (var name in missing)
    {
        int rc = await InstallComponentAsync(name);
        if (rc != 0)
        {
            return rc;
        }
    }
    DeleteRetiredFiles(index);
    return 0;
}

// Hardware summary for the Inno installer's component picker, as KEY=value lines. GPU identity is
// local NVML and always available; PACKS needs the pack index - if that fails it is emitted empty and
// the installer leaves component setup to the app's first launch. NVIDIA and GPU are the NVIDIA GPUs
// TensorRT runs on; NVIDIA_UNSUPPORTED names the ones too old for it (empty if none).
async Task<int> RecommendAsync()
{
    var (hasNvidia, sm, gpu, tooOld, native) = DetectGpu();
    // NVIDIA_NATIVE: an NVIDIA GPU that runs CUDA without TensorRT (RTX 30 and newer), where TensorRT
    // is optional rather than required, and off by default (setup starts its box unticked unless the
    // install has TensorRT)
    Console.WriteLine($"NVIDIA={(hasNvidia ? 1 : 0)}");
    Console.WriteLine($"GPU={gpu}");
    Console.WriteLine($"NVIDIA_UNSUPPORTED={tooOld}");
    Console.WriteLine($"NVIDIA_NATIVE={(native ? 1 : 0)}");
    string packs = "";
    string trtSize = "";
    // DECLINED: this install turned TensorRT down and doesn't have it (so setup starts its box
    // unticked); without the pack index, from the mark alone.
    bool trtRequired = TensorRtRequired((hasNvidia, sm, gpu, tooOld, native));
    bool declined = !trtRequired && ReadDeclined().Contains(TensorRtChoice.Alias);
    try
    {
        var index = await GetPackIndexAsync();
        var rec = RecommendedPacks(index, hasNvidia, sm);
        packs = string.Join(",", rec);
        declined = TensorRtDeclined(ReadInstalledComponents(index), trtRequired);
        long bytes = index.Packs.Where(p => rec.Contains(p.Name) && TensorRtChoice.Group(p.Name)).Sum(p => p.Bytes);
        if (bytes > 0)
        {
            trtSize = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / 1e9:0.0} GB");
        }
    }
    catch
    {
        // offline / no published packs yet
    }
    Console.WriteLine($"PACKS={packs}");
    // the download size of the TensorRT packs in PACKS ("2.3 GB"), for the label
    Console.WriteLine($"TRT_SIZE={trtSize}");
    Console.WriteLine($"DECLINED={(declined ? 1 : 0)}");
    return 0;
}

// ---- shared pack store ------------------------------------------------------------------------

// The GUI's pack names are the store's, except TensorRT-RTX: "trt-rtx" was aji_trtrtx.dll and its
// runtime, and now aji_trtrtx.dll ships in the core and the runtime is the store's "trtrtx-runtime".
static string StoreName(string pack) => pack == "trt-rtx" ? "trtrtx-runtime" : pack;
static string GuiName(string pack) => pack == "trtrtx-runtime" ? "trt-rtx" : pack;

static string? ReadManifestNested(string manifestPath, string key, string field)
{
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (doc.RootElement.TryGetProperty(key, out var o) && o.ValueKind == JsonValueKind.Object &&
            o.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s)
        {
            return s;
        }
    }
    catch { /* missing/unreadable manifest */ }
    return null;
}

static string Sha256Hex(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();

string StoreIndexPath() => Path.Combine(runtimeMirror!, $"packs-{(isWinRid ? "windows" : "linux")}-x64.json");

// The runtime release's index, checked against the package's pin, as the component list: the packs
// of the kinds this app uses, under the GUI's names. Files are the store's paths inside the pack.
async Task<PackIndex> GetStoreIndexAsync()
{
    string json = await StoreIndexJsonAsync();
    var packs = new List<Pack>();
    using var doc = JsonDocument.Parse(json);
    foreach (var e in doc.RootElement.GetProperty("packs").EnumerateArray())
    {
        string kind = e.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
        if (kind is not ("trt" or "trt-builder" or "trtrtx" or "models"))
        {
            continue; // dml-runtime ("private") ships in this app's core
        }
        var files = e.GetProperty("files").EnumerateArray()
            .Select(f => f.ValueKind == JsonValueKind.Object ? f.GetProperty("path").GetString() ?? "" : f.GetString() ?? "")
            .Where(f => f.Length > 0).ToList();
        packs.Add(new Pack(
            GuiName(e.GetProperty("name").GetString() ?? ""),
            e.GetProperty("asset").GetString() ?? "",
            e.GetProperty("url").GetString(),
            e.GetProperty("bytes").GetInt64(),
            files,
            null,
            e.TryGetProperty("installed_bytes", out var ib) ? ib.GetInt64() : 0));
    }
    return new PackIndex(ReadLocalVersion(), packs);
}

async Task<string> StoreIndexJsonAsync()
{
    if (runtimeMirror is not null)
    {
        return File.ReadAllText(StoreIndexPath());
    }
    using var client = NewClient();
    byte[] data = await client.GetByteArrayAsync(runtimeIndexUrl);
    if (Sha256Hex(data) != runtimeIndexSha!.ToLowerInvariant())
    {
        throw new InvalidOperationException("The runtime packs' index doesn't match the SHA-256 this version pins.");
    }
    return System.Text.Encoding.UTF8.GetString(data);
}

// This copy's ref in the store (aji-runtime show), or null when the ref show reads isn't this copy's:
// none, or the plain id's ref naming another copy (an installed copy next to a zip copy) or another
// path (this install before it was moved). Pack names are the store's.
StoreRef? ReadOwnRef()
{
    var (rc, stdout) = RunAjiRuntime(["show", .. StoreIdArgs()], capture: true);
    return rc == 0 ? StoreCopy.ParseOwnRef(stdout, appPath) : null;
}

// This copy's packs in the store, under the GUI's names (name -> (version, folder)): they count as
// installed here only when the ref is this copy's and inference/aji-runtime.json, which libaji and the
// app find them by, is there. Otherwise nothing is installed here, and the next install is a normal
// ensure for this copy (nothing is downloaded for packs the store already has).
Dictionary<string, (string Version, string Dir)> StorePacks(StoreRef? own)
{
    var packs = new Dictionary<string, (string Version, string Dir)>(StringComparer.OrdinalIgnoreCase);
    if (own is not null && File.Exists(Path.Combine(inferenceDir, "aji-runtime.json")))
    {
        foreach (var (name, pack) in own.Packs)
        {
            packs[GuiName(name)] = pack;
        }
    }
    return packs;
}

Dictionary<string, string> StoreInstalled(StoreRef? own) =>
    StorePacks(own).ToDictionary(kv => kv.Key, kv => kv.Value.Version, StringComparer.OrdinalIgnoreCase);

// The packs the store holds for this copy, under the GUI's names.
Dictionary<string, string> ReadStoreInstalled() => StoreInstalled(ReadOwnRef());

// What this install uses now: the store's packs, plus the ones an older version installed into the
// install folder (components.json), which the next ensure moves to the store.
HashSet<string> StoreWanted(PackIndex index)
{
    var want = new HashSet<string>(ReadStoreInstalled().Keys, StringComparer.OrdinalIgnoreCase);
    foreach (var name in ReadPrivateComponents(index).Keys)
    {
        if (index.Packs.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            want.Add(name);
        }
    }
    return want;
}

// Installs exactly `want` for this install (aji-runtime writes the ref and inference/aji-runtime.json,
// then frees what no app uses), taking matching files from the install folder first, then removes
// this folder's private copies.
int StoreEnsure(PackIndex index, HashSet<string> want)
{
    string indexArg = runtimeMirror is not null ? StoreIndexPath() : runtimeIndexUrl!;
    string sha = runtimeMirror is not null ? Sha256Hex(File.ReadAllBytes(indexArg)) : runtimeIndexSha!;
    // Install order as the index lists them.
    var ordered = index.Packs.Where(p => want.Contains(p.Name)).Select(p => StoreName(p.Name)).ToList();
    List<string> args =
    [
        "ensure", "--app-id", StoreAppId, .. (zipCopy ? new[] { "--per-copy" } : []), "--app-path", appPath,
        "--app-version", ReadLocalVersion(), "--index", indexArg, "--index-sha256", sha,
        "--want", string.Join(",", ordered), "--gpus", "none", "--aji-dir", inferenceDir,
        "--adopt-from", inferenceDir, "--adopt-from", installDir,
    ];
    if (runtimeMirror is not null)
    {
        args.AddRange(["--mirror", runtimeMirror]);
    }
    var (rc, _) = RunAjiRuntime(args, capture: false);
    if (rc != 0)
    {
        return rc;
    }
    RemovePrivatePackFiles(index);
    return 0;
}

// Drops this copy's ref. A ref show reads that names another copy is left alone (with the plain id an
// unref would drop it: an installed copy beside a zip copy that still has the plain ref).
int StoreUnref()
{
    int rc = 0;
    if (ReadOwnRef() is not null)
    {
        // the plain id with --app-path too: aji-runtime drops the plain ref only while it names this copy
        (rc, _) = RunAjiRuntime(["unref", .. StoreIdArgs(), .. (zipCopy ? Array.Empty<string>() : ["--app-path", appPath])], capture: false);
    }
    if (rc == 0)
    {
        TryDelete(() => File.Delete(Path.Combine(inferenceDir, "aji-runtime.json")));
    }
    return rc;
}

// libaji's own files ship in the core and always stay (aji_trtrtx.dll was in the trt-rtx pack).
static bool IsLibaji(string rel)
{
    string n = Path.GetFileName(rel).ToLowerInvariant();
    return (n.StartsWith("aji") && n.EndsWith(".dll")) || n.StartsWith("libaji");
}

// Where an older version put a pack's file in the install folder.
static string PrivatePath(Pack pack, string f) =>
    pack.Name.StartsWith("models-", StringComparison.Ordinal) ? $"models/{f}" : $"inference/{f}";

// Whether files an older version installed for a pack are still in the install folder.
bool PrivatePackFilesLeft(PackIndex index) =>
    ReadPrivateComponents(index).Count > 0 ||
    index.Packs.Any(p => p.Files.Any(f => !IsLibaji(f) && File.Exists(Path.Combine(installDir, PrivatePath(p, f)))));

// Once the store has them: delete what an older version installed for the store's packs (the files
// components.json recorded, and files identical to the store's), then forget them.
void RemovePrivatePackFiles(PackIndex index)
{
    var recorded = ReadPackFiles();
    var packs = StorePacks(ReadOwnRef());
    var have = packs.ToDictionary(kv => kv.Key, kv => kv.Value.Version, StringComparer.OrdinalIgnoreCase);
    var dirs = packs.ToDictionary(kv => kv.Key, kv => kv.Value.Dir, StringComparer.OrdinalIgnoreCase);
    // Recorded files of packs the store now has (a pack this install no longer uses has none left).
    int gone = DeleteInstallFiles(recorded.Where(kv => have.ContainsKey(kv.Key) || !index.Packs.Any(p => p.Name == kv.Key))
        .SelectMany(kv => kv.Value).Where(f => !IsLibaji(f)));
    foreach (var pack in index.Packs.Where(p => dirs.ContainsKey(p.Name)))
    {
        foreach (var f in pack.Files)
        {
            string rel = PrivatePath(pack, f);
            if (!IsLibaji(rel) && File.Exists(Path.Combine(installDir, rel)) && SameFile(Path.Combine(dirs[pack.Name], f), Path.Combine(installDir, rel)))
            {
                gone += DeleteInstallFiles([rel]);
            }
        }
    }
    // the packs are the store's now; only a decline stays (ComponentsFile.DeclinedOnly)
    var componentsPath = ComponentsFile.PathIn(installDir);
    if (ComponentsFile.DeclinedOnly(ComponentsFile.TryRead(componentsPath)) is string declinedOnly)
    {
        File.WriteAllText(componentsPath, declinedOnly);
    }
    else
    {
        TryDelete(() => File.Delete(componentsPath));
    }
    if (gone > 0)
    {
        Console.WriteLine($"Removed {gone} file(s) from the install folder that the shared pack store now holds.");
    }
    string models = Path.Combine(installDir, "models");
    TryDelete(() => { if (Directory.Exists(models) && !Directory.EnumerateFileSystemEntries(models).Any()) Directory.Delete(models); });
}

static bool SameFile(string a, string b)
{
    try
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (!fa.Exists || !fb.Exists || fa.Length != fb.Length)
        {
            return false;
        }
        using var sa = File.OpenRead(a);
        using var sb = File.OpenRead(b);
        return System.Security.Cryptography.SHA256.HashData(sa).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(sb));
    }
    catch
    {
        return false;
    }
}

// Runs aji-runtime. Its human output (stderr) is passed on line by line, as the app shows this
// updater's output; with `capture`, stdout is returned instead of shown (and only errors are shown).
// With `onStdoutLine`, each stdout line goes there as it arrives (and isn't shown); `onStderrLine` sees
// every stderr line. aji-runtime writes UTF-8 (paths can hold any character).
(int, string) RunAjiRuntime(IEnumerable<string> arguments, bool capture, Action<string>? onStdoutLine = null,
    Action<string>? onStderrLine = null)
{
    var psi = new ProcessStartInfo
    {
        FileName = ajiRuntime,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = System.Text.Encoding.UTF8,
        StandardErrorEncoding = System.Text.Encoding.UTF8,
        CreateNoWindow = true,
        WorkingDirectory = installDir,
    };
    foreach (var a in arguments)
    {
        psi.ArgumentList.Add(a);
    }
    using var p = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start aji-runtime");
    var stdout = Task.Run(() =>
    {
        var all = new System.Text.StringBuilder();
        string? l;
        while ((l = p.StandardOutput.ReadLine()) != null)
        {
            all.Append(l).Append('\n');
            onStdoutLine?.Invoke(l);
        }
        return all.ToString();
    });
    string? line;
    while ((line = p.StandardError.ReadLine()) != null)
    {
        if (!capture || line.StartsWith("error:", StringComparison.Ordinal))
        {
            Console.WriteLine(line.TrimEnd());
        }
        onStderrLine?.Invoke(line);
    }
    p.WaitForExit();
    string output = stdout.Result;
    if (!capture && onStdoutLine is null && output.Length > 0)
    {
        Console.Write(output);
    }
    return (p.ExitCode, output);
}

// `aji-runtime location --json`; null when aji-runtime can't say (older than 0.2.0, or an error).
AjiLocation? ReadLocation()
{
    var (rc, stdout) = RunAjiRuntime(["location", "--json"], capture: true);
    return rc == 0 ? StoreCopy.ParseLocation(stdout) : null;
}

// A zip copy keeps its packs inside its own folder unless told otherwise: before anything touches the
// store, a zip copy with no settings file and no packs of its own yet (no aji-runtime.json) gets one
// naming `runtime` (relative, so the folder can be moved or copied to another PC). An older zip copy
// that already has its packs in the per-user store stays there; installed copies use the per-user
// store. Needs aji-runtime 0.3.0+ (location's `source`); an older one is left as it is.
void DefaultZipStore()
{
    if (!storeMode || !zipCopy || File.Exists(Path.Combine(inferenceDir, "aji-runtime.json")))
    {
        return;
    }
    if (ReadLocation() is not { Source: "default", SettingsFile: { Length: > 0 } conf } || File.Exists(conf))
    {
        return;
    }
    var (rc, _) = RunAjiRuntime(["use", StoreCopy.InsideStore], capture: true);
    if (rc != 0)
    {
        Console.WriteLine("Couldn't set this copy's runtime folder; it uses the shared one.");
    }
}

// The bytes of the files in a folder (0 when it can't be read).
static long FolderBytes(string dir)
{
    try
    {
        return Directory.Exists(dir)
            ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
            : 0;
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
    {
        return 0;
    }
}

// `--storage --json`, for App Settings > Storage: which store this copy uses and whether it has its
// packs there. Exactly one JSON object on stdout; offline and quick (aji-runtime location and show
// only).
int StorageJson()
{
    // UTF-8 when redirected (the app reads it so); a terminal keeps the console's own writer
    var json = Console.IsOutputRedirected ? Utf8Writer(Console.OpenStandardOutput()) : Console.Out;
    // anything else (aji-runtime's errors, the updater's own) goes to stderr
    Console.SetOut(Console.IsErrorRedirected ? Utf8Writer(Console.OpenStandardError()) : Console.Error);
    if (!storeMode)
    {
        Console.WriteLine("This install doesn't keep its components in a pack store.");
        return 1;
    }
    DefaultZipStore();
    if (ReadLocation() is not { Source: not null, DefaultRoot: not null } loc)
    {
        Console.WriteLine("aji-runtime is too old to choose where the components are kept.");
        return 1;
    }
    // A folder that isn't there can't be read: this copy has its packs in it when it has aji-runtime.json.
    var packs = loc.Available ? StorePacks(ReadOwnRef()) : [];
    json.WriteLine(JsonSerializer.Serialize(new
    {
        choice = StoreCopy.Choice(loc, insideStoreDir),
        root = loc.Root,
        moved = loc.Moved,
        target = loc.Target,
        available = loc.Available,
        inside = insideStoreDir,
        shared = loc.DefaultRoot,
        installed = loc.Available ? packs.Count > 0 : File.Exists(Path.Combine(inferenceDir, "aji-runtime.json")),
        bytes = packs.Values.Sum(p => FolderBytes(p.Dir)),
    }));
    json.Flush();
    return 0;
}

// `--storage inside|shared|<folder>`: this copy uses that store from now on, and its packs move along
// (aji-runtime use: hard links or copies, never a download), and so do the app's TensorRT engines
// when nothing else uses the old store (MoveEngines).
// AJI_MOVE <copied> <total> lines go to stdout as they come. On failure the reason is the last line of
// output.
int StorageSwitch(string choice)
{
    if (Console.IsOutputRedirected)
    {
        Console.SetOut(Utf8Writer(Console.OpenStandardOutput()));
    }
    int Fail(string reason)
    {
        Console.WriteLine(reason);
        return 1;
    }
    if (!storeMode)
    {
        return Fail("This install doesn't keep its components in a pack store.");
    }
    // The app can stay open (it loads nothing from the store itself); an upscale can't.
    if (UpscaleRunning())
    {
        return Fail("Wait for the upscale to finish: its files can't be moved while they're in use.");
    }
    DefaultZipStore();
    if (ReadLocation() is not { Source: not null, DefaultRoot: not null } loc)
    {
        return Fail("aji-runtime is too old to choose where the components are kept.");
    }
    if (StoreCopy.UseTarget(choice, insideStoreDir, loc.DefaultRoot) is not { } target)
    {
        return Fail($"{choice}: give inside, shared or a full folder path.");
    }
    // Only this copy's ref moves along. Without one (nothing installed here yet, or the ref show reads is
    // another copy's) only the setting changes, and the next install goes there.
    bool own = ReadOwnRef() is not null;
    var arguments = new List<string> { "use", target };
    if (own)
    {
        arguments.AddRange(StoreIdArgs());
        if (!zipCopy)
        {
            arguments.AddRange(["--app-path", appPath]);
        }
        arguments.AddRange(["--aji-dir", inferenceDir]);
    }
    arguments.AddRange(["--progress", "lines"]);
    string? error = null;
    var (rc, _) = RunAjiRuntime(arguments, capture: false, onStdoutLine: line =>
    {
        if (line.StartsWith("AJI_MOVE ", StringComparison.Ordinal))
        {
            Console.WriteLine(line.Trim());
        }
        else if (line.Trim() == "AJI_WAIT")
        {
            Console.WriteLine("Waiting for another app that is changing the runtime folder...");
        }
    }, onStderrLine: line =>
    {
        if (line.StartsWith("error: ", StringComparison.Ordinal))
        {
            error = line["error: ".Length..].Trim();
        }
    });
    if (rc != 0)
    {
        return Fail(error ?? $"aji-runtime exited with {rc}; nothing was moved.");
    }
    var now = ReadLocation();
    if (now is not null)
    {
        MoveEngines(loc.Root, now.Root, loc.DefaultRoot);
    }
    Console.WriteLine(now is null ? "Done." : $"The components are now kept in {now.Folder}.");
    return 0;
}

// The app's TensorRT engines live in the store's folder (engines/mangajanai-gui, BackendService
// .EngineCacheDirectory). After a switch they go along (rebuilding one takes minutes) when nothing else
// uses the old store: aji-runtime removed it (its store.json is gone; it removes a store it emptied,
// only its own files), so the engines would only be left behind there, and would keep the folder from
// being chosen again. The engines in a store that others still use (the per-user one, a folder other
// apps share) stay for them, and this copy builds its own again. The old folder is removed if that
// leaves it empty. Best effort: an engine that can't be moved is built again.
static void MoveEngines(string fromRoot, string toRoot, string? sharedRoot)
{
    if (StoreCopy.SamePath(fromRoot, toRoot) || StoreCopy.SamePath(fromRoot, sharedRoot) ||
        File.Exists(Path.Combine(fromRoot, "store.json")))
    {
        return;
    }
    string from = Path.Combine(fromRoot, "engines", StoreCopy.AppId);
    string to = Path.Combine(toRoot, "engines", StoreCopy.AppId);
    try
    {
        if (Directory.Exists(from))
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.EnumerateFiles(from).ToList())
            {
                string dest = Path.Combine(to, Path.GetFileName(file));
                // one already there is the same engine (its name says what it was built from)
                TryDelete(() => { if (File.Exists(dest)) File.Delete(file); else File.Move(file, dest); });
            }
        }
        foreach (var dir in new[] { from, Path.Combine(fromRoot, "engines"), fromRoot })
        {
            TryDelete(() => { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); });
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"The TensorRT engines stay in {from}: {e.Message}");
    }
}

// Whether an upscale runs from this copy (inference/mangajanai_upscale, which loads the packs). The
// app and the updater load nothing from the store.
bool UpscaleRunning()
{
    string root = Path.GetFullPath(inferenceDir) + Path.DirectorySeparatorChar;
    return Process.GetProcesses().Any(p =>
    {
        try
        {
            return p.MainModule?.FileName is string f && Path.GetFullPath(f).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; } // exited, or not ours to inspect
        finally { p.Dispose(); }
    });
}

static TextWriter Utf8Writer(Stream stream) =>
    TextWriter.Synchronized(new StreamWriter(stream, new System.Text.UTF8Encoding(false)) { AutoFlush = true });

// Component packs are 7z archives rooted at the install dir; the bundled 7-Zip console extracts them.
void ExtractPack(string archive, string outDir)
{
    var psi = new ProcessStartInfo
    {
        FileName = Path.Combine(installDir, archiveTool),
        // -snl (Linux): restore symlinks as links
        Arguments = $"x \"{archive}\" -o\"{outDir}\" {(OperatingSystem.IsWindows() ? "" : "-snl ")}-y",
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true,
    };
    using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {archiveTool}");
    var stdout = p.StandardOutput.ReadToEndAsync();
    string err = p.StandardError.ReadToEnd();
    p.WaitForExit();
    stdout.Wait();
    if (p.ExitCode != 0)
    {
        throw new InvalidOperationException($"Extracting {Path.GetFileName(archive)} failed (exit {p.ExitCode}): {err}");
    }
}

static class Nvml
{
    [DllImport("nvml.dll")]
    public static extern int nvmlInit_v2();
    [DllImport("nvml.dll")]
    public static extern int nvmlShutdown();
    [DllImport("nvml.dll")]
    public static extern int nvmlDeviceGetCount_v2(out uint deviceCount);
    [DllImport("nvml.dll")]
    public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")]
    public static extern int nvmlDeviceGetCudaComputeCapability(IntPtr device, out int major, out int minor);
    [DllImport("nvml.dll")]
    public static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
}

record Release(string Tag, List<Asset> Assets);
record Asset(string Name, string Url);
// Dep: the manifest deps key that governs the pack's content. InstalledBytes: the pack's total size
// once extracted, to verify what is on disk really is this pack.
record Pack(string Name, string Asset, string? Url, long Bytes, List<string> Files, string? Dep, long InstalledBytes = 0);
record PackIndex(string PackageVersion, List<Pack> Packs);
