using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

// Also compiled into MangaJaNaiUpdater (linked, like GpuSupport.cs): keep it self-contained.
namespace MangaJaNaiConverterGui.Services
{
    // The updater's components.json at the install root: "installed" (pack -> version) and "files"
    // (pack -> the files it put in the install folder), written once the updater installed packs
    // there, and "declined" (components the user turned down: "tensorrt"). A file without
    // "installed" (a decline only, as a store install keeps it) records no packs: they are inferred
    // from disk, as without a file.
    public static class ComponentsFile
    {
        public const string FileName = "components.json";

        public static string PathIn(string root) => Path.Join(root, FileName);

        // The file's text, or null when it's missing or can't be read.
        public static string? TryRead(string path)
        {
            try
            {
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        static JsonObject? Parse(string? json)
        {
            if (json is null)
            {
                return null;
            }
            try
            {
                return JsonNode.Parse(json) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // The packs it records, or null when it records none (no file, unreadable, or a decline only).
        public static Dictionary<string, string>? ReadInstalled(string? json)
        {
            if (Parse(json)?["installed"] is not JsonObject installed)
            {
                return null;
            }
            var packs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in installed)
            {
                packs[name] = value is JsonValue v && v.TryGetValue(out string? s) ? s : "";
            }
            return packs;
        }

        public static HashSet<string> ReadDeclined(string? json)
        {
            var declined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Parse(json)?["declined"] is JsonArray array)
            {
                foreach (var e in array)
                {
                    if (e is JsonValue v && v.TryGetValue(out string? name) && name.Length > 0)
                    {
                        declined.Add(name);
                    }
                }
            }
            return declined;
        }

        public static bool TensorRtDeclined(string root) => ReadDeclined(TryRead(PathIn(root))).Contains(TensorRtChoice.Alias);

        // The file's text: installed null leaves "installed" out (nothing recorded), files null leaves
        // "files" out, and "declined" is written only when it names something.
        public static string Write(IReadOnlyDictionary<string, string>? installed, IReadOnlyDictionary<string, List<string>>? files, IEnumerable<string> declined)
        {
            var root = new JsonObject();
            if (installed is not null)
            {
                var o = new JsonObject();
                foreach (var (name, version) in installed)
                {
                    o[name] = version;
                }
                root["installed"] = o;
            }
            if (files is not null)
            {
                var o = new JsonObject();
                foreach (var (name, list) in files)
                {
                    o[name] = new JsonArray([.. list.Select(f => (JsonNode?)JsonValue.Create(f))]);
                }
                root["files"] = o;
            }
            var marks = declined.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (marks.Count > 0)
            {
                root["declined"] = new JsonArray([.. marks.Select(m => (JsonNode?)JsonValue.Create(m))]);
            }
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        // The file's new text after a change to TensorRT's mark (true: declined, false: taken back),
        // the rest kept as it is; null when there's nothing to write (no change, or taking back a mark
        // on a tree without a file). A tree without a file gets the mark alone, so its packs are still
        // inferred from disk.
        public static string? WithTensorRtChange(string? json, bool? change)
        {
            if (change is null || (json is null && change == false))
            {
                return null;
            }
            var root = Parse(json) ?? new JsonObject();
            var marks = TensorRtChoice.WithTensorRt(ReadDeclined(json), change)
                .Order(StringComparer.OrdinalIgnoreCase).ToList();
            root.Remove("declined");
            if (marks.Count > 0)
            {
                root["declined"] = new JsonArray([.. marks.Select(m => (JsonNode?)JsonValue.Create(m))]);
            }
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        // Once the shared pack store holds the packs, the file records none: what's left is the
        // declined marks alone, or nothing (null: delete the file).
        public static string? DeclinedOnly(string? json) =>
            ReadDeclined(json) is { Count: > 0 } declined ? Write(null, null, declined) : null;
    }

    // The TensorRT component as one choice for the updater: "tensorrt" in --include, --exclude and
    // --decline stands for its packs (every trt-* pack: the runtime, the builder packs, trt-rtx), and
    // the declined mark keeps --auto from installing them. tensorRtRequired: CUDA can't run here
    // without TensorRT (Linux with only RTX 20 / GTX 16 series GPUs, where there's no DirectML), so
    // TensorRT can't be declined there. offByDefault: an NVIDIA GPU here runs the built-in CUDA kernels
    // (compute capability 8.0+, RTX 30 series and newer), which run every default model, so TensorRT
    // is optional and off unless asked for, as if declined; RTX 20 / GTX 16 series alone need it, so
    // it's on by default.
    public static class TensorRtChoice
    {
        public const string Alias = "tensorrt";

        public static bool Group(string pack) => pack.StartsWith("trt-", StringComparison.OrdinalIgnoreCase);

        static bool IsAlias(string name) => name.Equals(Alias, StringComparison.OrdinalIgnoreCase);

        // Whether a list (--include, --exclude) names TensorRT by its alias.
        public static bool Names(IEnumerable<string> names) => names.Any(IsAlias);

        // Declined counts while TensorRT's runtime isn't installed (once it is, its packs stay
        // current), and not where CUDA needs it.
        public static bool Declined(IEnumerable<string> declined, IReadOnlyDictionary<string, string> installed, bool tensorRtRequired = false) =>
            !tensorRtRequired && declined.Any(IsAlias) && !installed.ContainsKey("trt-runtime");

        // TensorRT is off: its runtime isn't installed, CUDA doesn't need it, and the user turned it
        // down or it's off by default here. An install that has it keeps it current either way.
        public static bool Off(IEnumerable<string> declined, IReadOnlyDictionary<string, string> installed, bool tensorRtRequired,
                               bool offByDefault) =>
            !tensorRtRequired && (declined.Any(IsAlias) || offByDefault) && !installed.ContainsKey("trt-runtime");

        // Whether --auto installs (or keeps current) a pack without being asked: an installed one, or
        // one matched to this hardware (rec), a TensorRT one only while TensorRT isn't off (trtOff).
        public static bool Preselect(string pack, IReadOnlyDictionary<string, string> installed, IEnumerable<string> rec, bool trtOff) =>
            installed.ContainsKey(pack) || (rec.Contains(pack, StringComparer.OrdinalIgnoreCase) && !(Group(pack) && trtOff));

        // --auto's --include / --exclude with the alias expanded and the declined mark applied:
        // include tensorrt takes the TensorRT packs this hardware needs (rec); exclude tensorrt leaves
        // out every TensorRT pack (installed ones: kept but not updated in the install folder, removed
        // in the shared pack store, which installs exactly what's wanted); declined, or off by default
        // (Off), leaves out the ones that aren't installed.
        public static (HashSet<string> Include, HashSet<string> Exclude) AutoChoices(
            IEnumerable<string> autoInclude, IEnumerable<string> autoExclude, IEnumerable<string> published,
            IEnumerable<string> rec, IReadOnlyDictionary<string, string> installed, IEnumerable<string> declined,
            bool tensorRtRequired = false, bool offByDefault = false)
        {
            var include = new HashSet<string>(autoInclude.Where(n => !IsAlias(n)), StringComparer.OrdinalIgnoreCase);
            var exclude = new HashSet<string>(autoExclude.Where(n => !IsAlias(n)), StringComparer.OrdinalIgnoreCase);
            if (autoInclude.Any(IsAlias))
            {
                include.UnionWith(rec.Where(Group));
            }
            if (autoExclude.Any(IsAlias) && !tensorRtRequired)
            {
                exclude.UnionWith(published.Where(Group));
                include.ExceptWith(exclude);
            }
            else if (Off(declined, installed, tensorRtRequired, offByDefault))
            {
                exclude.UnionWith(published.Where(n => Group(n) && !installed.ContainsKey(n) && !include.Contains(n)));
            }
            return (include, exclude);
        }

        // The change an --auto run makes to the mark: --exclude tensorrt declines it, --include of it
        // (or of a TensorRT pack) takes that back.
        public static bool? AutoChange(IEnumerable<string> autoInclude, IEnumerable<string> autoExclude, bool tensorRtRequired) =>
            autoExclude.Any(IsAlias) ? (tensorRtRequired ? null : true)
            : autoInclude.Any(n => IsAlias(n) || Group(n)) ? false
            : null;

        // --decline tensorrt
        public static bool? DeclineChange(bool tensorRtRequired) => tensorRtRequired ? null : true;

        // --install of a pack: a TensorRT pack takes a decline back.
        public static bool? InstallChange(string pack) => Group(pack) ? false : null;

        // --remove of a pack: removing TensorRT's runtime declines it, so an update doesn't bring it back.
        public static bool? RemoveChange(string pack, bool tensorRtRequired) =>
            pack.Equals("trt-runtime", StringComparison.OrdinalIgnoreCase) && !tensorRtRequired ? true : null;

        // The declined marks with a change to TensorRT's (true: declined, false: taken back, null: none).
        public static HashSet<string> WithTensorRt(IEnumerable<string> declined, bool? change)
        {
            var result = new HashSet<string>(declined, StringComparer.OrdinalIgnoreCase);
            if (change == true)
            {
                result.Add(Alias);
            }
            else if (change == false)
            {
                result.Remove(Alias);
            }
            return result;
        }

        // Whether CUDA needs TensorRT on this PC (so it can't be declined): Linux, which has no
        // DirectML, with NVIDIA GPUs of which none runs the built-in CUDA kernels (RTX 20 / GTX 16
        // series only).
        public static bool Required(bool windows, bool hasNvidia, bool nativeGpu) => !windows && hasNvidia && !nativeGpu;
    }
}
