using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MangaJaNaiConverterGui.Services;
using MangaJaNaiConverterGui.ViewModels;
using Xunit;

namespace MangaJaNaiConverterGui.Tests
{
    // The updater's --components --json output, with the messages an updater can print.
    public class ComponentsOutputTests
    {
        const string Object = """{"gpu":{"nvidia":true,"sm":"sm120","name":"RTX 5090","unsupported":""},"packs":[]}""";

        [Fact]
        public void AMessageAheadOfTheObjectIsANote()
        {
            var output = "Removed 3 file(s) from the install folder that the shared pack store now holds.\r\n" + Object + "\r\n";
            var (json, messages) = ComponentsOutput.Split(output);
            Assert.Equal(Object, json);
            Assert.Equal(["Removed 3 file(s) from the install folder that the shared pack store now holds."],
                ComponentsOutput.Notes(null, messages));
        }

        [Fact]
        public void TheObjectsNotesWin()
        {
            var (json, messages) = ComponentsOutput.Split(Object + "\n");
            Assert.Equal(Object, json);
            Assert.Empty(messages);
            Assert.Equal(["a note"], ComponentsOutput.Notes(new[] { "a note", "", null }, messages));
            Assert.Empty(ComponentsOutput.Notes(Enumerable.Empty<string?>(), messages));
        }

        [Fact]
        public void AnUpdaterErrorHasNoObject()
        {
            var (json, messages) = ComponentsOutput.Split("Updater error: No such host is known.\n");
            Assert.Null(json);
            Assert.Equal(["Updater error: No such host is known."], messages);
        }

        // components.json: the decline mark next to the packs, kept through every rewrite.
        [Fact]
        public void TheDeclineMarkIsKeptWithThePacks()
        {
            var json = ComponentsFile.Write(new Dictionary<string, string> { ["models-mangajanai"] = "1" },
                new Dictionary<string, List<string>> { ["models-mangajanai"] = ["a.onnx"] }, ["tensorrt"]);
            Assert.Equal("1", ComponentsFile.ReadInstalled(json)!["models-mangajanai"]);
            Assert.Equal(["tensorrt"], ComponentsFile.ReadDeclined(json));

            // taking it back keeps the packs
            var back = ComponentsFile.WithTensorRtChange(json, false)!;
            Assert.Empty(ComponentsFile.ReadDeclined(back));
            Assert.Equal("1", ComponentsFile.ReadInstalled(back)!["models-mangajanai"]);
            Assert.DoesNotContain("declined", back);
        }

        [Fact]
        public void ADeclineAloneRecordsNoPacks()
        {
            // a tree without a file: the mark alone, so its packs are still inferred from disk
            var json = ComponentsFile.WithTensorRtChange(null, true);
            Assert.Null(ComponentsFile.ReadInstalled(json));
            Assert.Equal(["tensorrt"], ComponentsFile.ReadDeclined(json));
            Assert.Null(ComponentsFile.WithTensorRtChange(null, false));
            Assert.Null(ComponentsFile.WithTensorRtChange(json, null));

            // the store holds the packs: what's left is the mark, or nothing
            var full = ComponentsFile.Write(new Dictionary<string, string> { ["trt-rtx"] = "1" }, null, ["tensorrt"]);
            Assert.Equal(["tensorrt"], ComponentsFile.ReadDeclined(ComponentsFile.DeclinedOnly(full)));
            Assert.Null(ComponentsFile.ReadInstalled(ComponentsFile.DeclinedOnly(full)));
            Assert.Null(ComponentsFile.DeclinedOnly(ComponentsFile.Write(new Dictionary<string, string>(), null, [])));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[1]")]
        [InlineData("""{"declined": "tensorrt"}""")]
        public void ABrokenFileDeclinesNothing(string json)
        {
            Assert.Empty(ComponentsFile.ReadDeclined(json));
            Assert.Null(ComponentsFile.ReadInstalled(json));
        }

        static readonly string[] Published = ["trt-runtime", "trt-sm86", "trt-ptx", "trt-rtx", "models-mangajanai", "models-illustrationjanai"];
        static readonly string[] Rec = ["trt-runtime", "trt-sm86", "trt-rtx", "models-mangajanai"];
        static readonly Dictionary<string, string> NothingInstalled = [];

        // --auto --include tensorrt takes the TensorRT packs this GPU needs.
        [Fact]
        public void IncludeTensorRtTakesItsRecommendedPacks()
        {
            var (include, exclude) = TensorRtChoice.AutoChoices(["tensorrt"], [], Published, Rec, NothingInstalled, ["tensorrt"]);
            Assert.Equal(["trt-rtx", "trt-runtime", "trt-sm86"], include.Order());
            Assert.Equal(["trt-ptx"], exclude); // still declined for the packs this GPU doesn't need
            Assert.False(TensorRtChoice.AutoChange(["tensorrt"], [], false)); // and takes the decline back
        }

        // --auto --exclude tensorrt leaves every TensorRT pack out, and declines it.
        [Fact]
        public void ExcludeTensorRtLeavesEveryTensorRtPackOut()
        {
            var (include, exclude) = TensorRtChoice.AutoChoices([], ["tensorrt", "models-illustrationjanai"], Published, Rec, NothingInstalled, []);
            Assert.Empty(include);
            Assert.Equal(["models-illustrationjanai", "trt-ptx", "trt-rtx", "trt-runtime", "trt-sm86"], exclude.Order());
            Assert.True(TensorRtChoice.AutoChange([], ["tensorrt"], false));
        }

        // Declined: --auto leaves out the TensorRT packs that aren't installed.
        [Fact]
        public void DeclinedTensorRtIsNotInstalledByAuto()
        {
            var (_, exclude) = TensorRtChoice.AutoChoices([], [], Published, Rec, NothingInstalled, ["tensorrt"]);
            Assert.Equal(["trt-ptx", "trt-rtx", "trt-runtime", "trt-sm86"], exclude.Order());
            Assert.Null(TensorRtChoice.AutoChange([], [], false));
        }

        // What --auto installs: the packs it preselects or is asked for, minus what it leaves out.
        static List<string> AutoInstalls(string[] include, string[] exclude, Dictionary<string, string> installed, string[] declined,
                                         bool offByDefault, bool tensorRtRequired = false)
        {
            var (inc, exc) = TensorRtChoice.AutoChoices(include, exclude, Published, Rec, installed, declined, tensorRtRequired, offByDefault);
            bool off = TensorRtChoice.Off(declined, installed, tensorRtRequired, offByDefault);
            return Published.Where(p => (TensorRtChoice.Preselect(p, installed, Rec, off) || inc.Contains(p)) && !exc.Contains(p))
                .Order().ToList();
        }

        // RTX 30 series and newer (the built-in CUDA kernels run every default model): TensorRT is off
        // by default, so a fresh --auto installs only the models; RTX 20 / GTX 16 series alone: it's on.
        [Fact]
        public void TensorRtIsOffByDefaultWhereTheBuiltInKernelsRun()
        {
            Assert.Equal(["models-mangajanai"], AutoInstalls([], [], NothingInstalled, [], offByDefault: true));
            Assert.Equal(["models-mangajanai", "trt-rtx", "trt-runtime", "trt-sm86"], AutoInstalls([], [], NothingInstalled, [], offByDefault: false));
            // Linux with only RTX 20 / GTX 16 series: CUDA needs it, whatever was declined
            Assert.Equal(["models-mangajanai", "trt-rtx", "trt-runtime", "trt-sm86"],
                         AutoInstalls([], [], NothingInstalled, ["tensorrt"], offByDefault: false, tensorRtRequired: true));
        }

        // An install that has TensorRT keeps it current where it's off by default.
        [Fact]
        public void AnInstalledTensorRtStaysCurrentWhereItsOffByDefault()
        {
            var installed = new Dictionary<string, string> { ["trt-runtime"] = "1", ["models-mangajanai"] = "1" };
            Assert.False(TensorRtChoice.Off([], installed, false, offByDefault: true));
            Assert.Equal(["models-mangajanai", "trt-rtx", "trt-runtime", "trt-sm86"], AutoInstalls([], [], installed, [], offByDefault: true));
        }

        // Asked for (--include tensorrt: setup's box, App Settings, install.sh --tensorrt), it installs
        // where it's off by default.
        [Fact]
        public void IncludeTensorRtInstallsItWhereItsOffByDefault()
        {
            Assert.Equal(["models-mangajanai", "trt-rtx", "trt-runtime", "trt-sm86"],
                         AutoInstalls(["tensorrt"], [], NothingInstalled, [], offByDefault: true));
        }

        // Once TensorRT's runtime is installed, a decline doesn't count: its packs stay current.
        [Fact]
        public void AnInstalledRuntimeOutranksTheDecline()
        {
            var installed = new Dictionary<string, string> { ["trt-runtime"] = "1" };
            Assert.False(TensorRtChoice.Declined(["tensorrt"], installed));
            var (_, exclude) = TensorRtChoice.AutoChoices([], [], Published, Rec, installed, ["tensorrt"]);
            Assert.Empty(exclude);
        }

        // Where CUDA needs TensorRT (Linux with only RTX 20 / GTX 16 series GPUs), it can't be declined.
        [Fact]
        public void RequiredTensorRtCantBeDeclined()
        {
            Assert.True(TensorRtChoice.Required(windows: false, hasNvidia: true, nativeGpu: false));
            Assert.False(TensorRtChoice.Required(windows: false, hasNvidia: true, nativeGpu: true));
            Assert.False(TensorRtChoice.Required(windows: true, hasNvidia: true, nativeGpu: false));
            Assert.False(TensorRtChoice.Required(windows: false, hasNvidia: false, nativeGpu: false));

            Assert.False(TensorRtChoice.Declined(["tensorrt"], NothingInstalled, tensorRtRequired: true));
            var (_, exclude) = TensorRtChoice.AutoChoices([], ["tensorrt"], Published, Rec, NothingInstalled, ["tensorrt"], tensorRtRequired: true);
            Assert.Empty(exclude);
            Assert.Null(TensorRtChoice.AutoChange([], ["tensorrt"], true));
            Assert.Null(TensorRtChoice.DeclineChange(true));
            Assert.Null(TensorRtChoice.RemoveChange("trt-runtime", true));
        }

        [Fact]
        public void InstallingOrRemovingTensorRtChangesTheMark()
        {
            Assert.False(TensorRtChoice.InstallChange("trt-sm86"));
            Assert.Null(TensorRtChoice.InstallChange("models-mangajanai"));
            Assert.True(TensorRtChoice.RemoveChange("trt-runtime", false));
            Assert.Null(TensorRtChoice.RemoveChange("trt-rtx", false));
            Assert.True(TensorRtChoice.DeclineChange(false));
            Assert.True(TensorRtChoice.Names(["models-mangajanai", "TensorRT"]));
            Assert.False(TensorRtChoice.Names(["trt-runtime"]));
        }

        // App Settings reads the updater's "native" and per-pack "declined" (older updaters have neither).
        [Theory]
        [InlineData("""{"gpu":{"nvidia":true,"sm":"sm86","name":"RTX 3080","unsupported":"","native":true},"declined":["tensorrt"],"packs":[{"name":"trt-runtime","bytes":1,"installed":false,"recommended":false,"optional":true,"declined":true}]}""",
            "not selected", "Optional.")]
        [InlineData("""{"gpu":{"nvidia":true,"sm":"sm86","name":"RTX 3080","unsupported":"","native":true},"packs":[{"name":"trt-runtime","bytes":1,"installed":false,"recommended":false,"optional":true}]}""",
            "optional", "Optional.")]
        [InlineData("""{"gpu":{"nvidia":true,"sm":"sm75","name":"RTX 2080","unsupported":"","native":false},"packs":[{"name":"trt-runtime","bytes":1,"installed":false,"recommended":true}]}""",
            "recommended", "Required for")]
        public async Task AppSettingsShowsTheTensorRtChoice(string json, string state, string description)
        {
            var vm = new MainWindowViewModel(new FakeBackendService([]), new FakeUpdateManagerService { ComponentsJson = json });
            await vm.RefreshComponents();
            var trt = Assert.Single(vm.Components, c => c.Name == "trt-runtime");
            Assert.Equal(state, trt.StateText);
            Assert.StartsWith(description, trt.Description);
        }
    }
}
