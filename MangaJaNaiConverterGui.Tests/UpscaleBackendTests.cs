using MangaJaNaiConverterGui.Drivers;
using MangaJaNaiConverterGui.Services;
using MangaJaNaiConverterGui.ViewModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace MangaJaNaiConverterGui.Tests
{
    // The App Settings backend choice -> what mangajanai_upscale is asked for.
    public class UpscaleBackendTests
    {
        [Theory]
        [InlineData("Auto", "Auto", false, new[] { "cuda", "directml" })]
        [InlineData("CUDA", "Auto", false, new[] { "cuda" })]
        [InlineData("CUDA", "TensorRT", false, new[] { "cuda" })]
        [InlineData("CUDA", "TensorRT-RTX", false, new[] { "tensorrt-rtx", "cuda" })]
        [InlineData("DirectML", "Auto", false, new[] { "directml" })]
        // A value from a newer version (or garbage) is Auto.
        [InlineData("SomethingNew", "Auto", false, new[] { "cuda", "directml" })]
        [InlineData(null, null, false, new[] { "cuda", "directml" })]
        // With the TensorRT-RTX component installed, its list comes after CUDA's (Auto), or first
        // with it as the engine fallback; the TensorRT fallback doesn't ask it.
        [InlineData("Auto", "Auto", true, new[] { "cuda", "tensorrt-rtx", "directml" })]
        [InlineData("CUDA", "Auto", true, new[] { "cuda", "tensorrt-rtx" })]
        [InlineData("CUDA", "TensorRT", true, new[] { "cuda" })]
        [InlineData("CUDA", "TensorRT-RTX", true, new[] { "tensorrt-rtx", "cuda" })]
        [InlineData("DirectML", "TensorRT-RTX", true, new[] { "directml" })]
        // the backends saved before CUDA: CUDA (the fallback is the setting's own)
        [InlineData("TensorRT", "Auto", false, new[] { "cuda" })]
        [InlineData("TensorRT-RTX", "TensorRT-RTX", true, new[] { "tensorrt-rtx", "cuda" })]
        public void DeviceListQueries(string? choice, string? fallback, bool trtRtxInstalled, string[] backends) =>
            Assert.Equal(backends, UpscaleBackends.DeviceQueryOrder(choice, fallback, trtRtxInstalled, windows: true));

        // Linux has CUDA (on TensorRT) only: DirectML (from a copied settings file) is Auto, which is
        // CUDA, and the TensorRT-RTX fallback is Auto.
        [Theory]
        [InlineData("Auto", "Auto")]
        [InlineData("CUDA", "CUDA")]
        [InlineData("TensorRT", "CUDA")]
        [InlineData("TensorRT-RTX", "CUDA")]
        [InlineData("DirectML", "Auto")]
        [InlineData(null, "Auto")]
        public void LinuxDeviceListQueries(string? choice, string normalized)
        {
            Assert.Equal(["cuda"], UpscaleBackends.DeviceQueryOrder(choice, "TensorRT-RTX", trtRtxInstalled: false, windows: false));
            Assert.Equal(normalized, UpscaleBackends.Normalize(choice, windows: false));
            Assert.Equal("Auto", UpscaleBackends.NormalizeFallback("TensorRT-RTX", windows: false));
            Assert.Equal("cuda", UpscaleBackends.CudaCliName("TensorRT", windows: false));
        }

        // CUDA under any of its names, any case.
        [Theory]
        [InlineData("CUDA", "CUDA")]
        [InlineData("cuda", "CUDA")]
        [InlineData("cuda-native", "CUDA")]
        [InlineData("TensorRT", "CUDA")]
        [InlineData("tensorrt", "CUDA")]
        [InlineData("TensorRT-RTX", "CUDA")]
        [InlineData("directml", "DirectML")]
        [InlineData("Auto", "Auto")]
        [InlineData("Vulkan", "Auto")]
        public void BackendNames(string saved, string normalized) =>
            Assert.Equal(normalized, UpscaleBackends.Normalize(saved, windows: true));

        // A saved TensorRT or TensorRT-RTX backend is CUDA with that engine fallback.
        [Theory]
        [InlineData("TensorRT", "CUDA", "TensorRT")]
        [InlineData("tensorrt", "CUDA", "TensorRT")]
        [InlineData("TensorRT-RTX", "CUDA", "TensorRT-RTX")]
        [InlineData("CUDA", "CUDA", null)]
        [InlineData("Auto", "Auto", null)]
        [InlineData("DirectML", "DirectML", null)]
        [InlineData("Vulkan", "Vulkan", null)] // a newer version's: kept as it is
        public void SavedBackendsMigrate(string saved, string backend, string? fallback) =>
            Assert.Equal((backend, fallback), UpscaleBackends.Migrate(saved));

        [Theory]
        [InlineData("Auto", "Auto", "cuda", "cuda")]
        [InlineData("Auto", "TensorRT", "cuda", "cuda")] // Auto uses Auto's engines
        [InlineData("Auto", "Auto", "tensorrt-rtx", "cuda")]
        [InlineData("Auto", "Auto", "directml", "directml")]
        [InlineData("CUDA", "Auto", "cuda", "cuda")]
        [InlineData("CUDA", "TensorRT", "cuda", "tensorrt")]
        [InlineData("CUDA", "TensorRT-RTX", "tensorrt-rtx", "tensorrt-rtx")]
        // TensorRT-RTX listed nothing, so the devices came from CUDA's list: still TensorRT-RTX (the
        // CLI falls back to TensorRT itself).
        [InlineData("CUDA", "TensorRT-RTX", "cuda", "tensorrt-rtx")]
        [InlineData("TensorRT-RTX", "TensorRT-RTX", "cuda", "tensorrt-rtx")]
        [InlineData("DirectML", "Auto", "directml", "directml")]
        // No device found at all: the CLI picks.
        [InlineData("CUDA", "TensorRT-RTX", null, "auto")]
        [InlineData("CUDA", "Auto", null, "auto")]
        [InlineData("SomethingNew", "Auto", "cuda", "cuda")]
        public void UpscaleBackend(string choice, string fallback, string? listedBy, string cli) =>
            Assert.Equal(cli, UpscaleBackends.UpscaleBackend(choice, fallback, listedBy, windows: true));

        // The run itself: Auto on CUDA devices runs as auto on Windows, so the CLI can take a model
        // the built-in kernels can't run to DirectML; everything else as UpscaleBackend.
        [Theory]
        [InlineData("Auto", "cuda", true, "auto")]
        [InlineData("Auto", "tensorrt-rtx", true, "auto")]
        [InlineData("Auto", "directml", true, "directml")]
        [InlineData("Auto", "cuda", false, "cuda")]
        [InlineData("CUDA", "cuda", true, "cuda")]
        [InlineData("DirectML", "directml", true, "directml")]
        [InlineData("Auto", null, true, "auto")]
        public void RunBackend(string choice, string? listedBy, bool windows, string cli) =>
            Assert.Equal(cli, UpscaleBackends.RunBackend(choice, "Auto", listedBy, windows));

        [Theory]
        [InlineData("cuda", "CUDA")]
        [InlineData("tensorrt", "CUDA")]
        [InlineData("tensorrt-rtx", "CUDA")]
        [InlineData("directml", "DirectML")]
        [InlineData("auto", "Auto")]
        public void DisplayNames(string cli, string name) =>
            Assert.Equal(name, UpscaleBackends.DisplayName(cli));

        [Theory]
        [InlineData("cuda", "Using CUDA.")]
        [InlineData("tensorrt", "Using CUDA, with TensorRT engines for the models the built-in CUDA kernels can't run.")]
        [InlineData("tensorrt-rtx", "Using CUDA, with TensorRT-RTX engines for the models the built-in CUDA kernels can't run. If TensorRT-RTX can't run on this GPU, TensorRT is used instead.")]
        [InlineData("directml", "Using DirectML.")]
        public void UsingTexts(string cli, string text) =>
            Assert.Equal(text, UpscaleBackends.UsingText(cli));

        // Only the TensorRT-RTX engine fallback needs a component of its own (not TensorRT's runtime).
        [Fact(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        public void OnlyTheTensorRtRtxFallbackNeedsItsComponent()
        {
            Assert.Null(UpscaleBackends.MissingComponentsMessage("Auto", "TensorRT-RTX", false));
            Assert.Null(UpscaleBackends.MissingComponentsMessage("CUDA", "Auto", false));
            Assert.Null(UpscaleBackends.MissingComponentsMessage("CUDA", "TensorRT", false));
            Assert.Null(UpscaleBackends.MissingComponentsMessage("DirectML", "TensorRT-RTX", false));
            Assert.Null(UpscaleBackends.MissingComponentsMessage("CUDA", "TensorRT-RTX", true));
            Assert.Equal("The TensorRT-RTX engine fallback needs the \"TensorRT-RTX\" component. Install it in App Settings > Components, or choose another engine fallback.",
                UpscaleBackends.MissingComponentsMessage("CUDA", "TensorRT-RTX", false));
        }

        // The names the messages use are the component manager's titles.
        [Fact]
        public void MessageNamesMatchComponentTitles()
        {
            Assert.Equal("TensorRT-RTX", new ComponentItem("trt-rtx", 0, false, false).Title);
            Assert.Equal("TensorRT engines", new ComponentItem("trt-runtime", 0, false, false).Title);
        }

        // A TensorRT pack the user turned down says so; TensorRT's text says whether it's needed.
        [Fact]
        public void ADeclinedTensorRtPackIsNotSelected()
        {
            Assert.Equal("not selected", new ComponentItem("trt-runtime", 0, false, true, declined: true).StateText);
            Assert.Equal("optional", new ComponentItem("trt-runtime", 0, false, true).StateText);
            Assert.Equal("optional", new ComponentItem("trt-sm86", 0, false, true).StateText);
            Assert.Equal("recommended", new ComponentItem("trt-runtime", 0, false, true, tensorRtRequired: true).StateText);
            Assert.Equal("recommended", new ComponentItem("models-mangajanai", 0, false, true).StateText);
            Assert.Equal("installed", new ComponentItem("trt-runtime", 0, true, true, declined: true).StateText);
            Assert.Equal("available", new ComponentItem("trt-rtx", 0, false, false, declined: true).StateText);
            Assert.StartsWith("Required for", new ComponentItem("trt-runtime", 0, false, true, tensorRtRequired: true).Description);
            Assert.StartsWith("Optional.", new ComponentItem("trt-runtime", 0, false, true).Description);
        }

        // trt-rtx is listed on any NVIDIA machine (recommended or not), so it can be installed anywhere.
        [Theory]
        [InlineData("trt-rtx", false, false, true, true)]
        [InlineData("trt-rtx", false, false, false, false)]
        [InlineData("trt-rtx", true, false, false, true)]
        [InlineData("trt-sm89", false, false, true, false)]
        [InlineData("trt-sm120", false, true, true, true)]
        [InlineData("trt-runtime", true, false, false, true)]
        public void ComponentsShown(string name, bool installed, bool recommended, bool nvidia, bool shown) =>
            Assert.Equal(shown, ComponentItem.IsShown(name, installed, recommended, nvidia));

        // The DAT2/HAT variants: bf16 where installed or recommended (an NVIDIA GPU that runs bf16);
        // fp32 where installed, recommended, or while upscales run on DirectML (even on a GPU that
        // runs bf16, where it isn't recommended).
        [Theory]
        [InlineData("models-illustrationjanai-bf16", false, false, true, false, false)]
        [InlineData("models-illustrationjanai-bf16", false, true, true, false, true)]
        [InlineData("models-illustrationjanai-bf16", true, false, true, false, true)]
        [InlineData("models-illustrationjanai-bf16", false, false, true, true, false)]
        [InlineData("models-illustrationjanai-fp32", false, false, true, false, false)]
        [InlineData("models-illustrationjanai-fp32", false, false, true, true, true)]
        [InlineData("models-illustrationjanai-fp32", false, false, false, true, true)]
        [InlineData("models-illustrationjanai-fp32", false, true, false, false, true)]
        [InlineData("models-illustrationjanai-fp32", true, false, true, false, true)]
        [InlineData("models-illustrationjanai", false, true, false, true, true)]
        [InlineData("trt-sm89", false, false, true, true, false)]
        public void PrecisionPacksShown(string name, bool installed, bool recommended, bool nvidia, bool directMl, bool shown) =>
            Assert.Equal(shown, ComponentItem.IsShown(name, installed, recommended, nvidia, directMl));

        [Theory(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        [InlineData("models-mangajanai", "MangaJaNai models (grayscale manga)")]
        [InlineData("models-illustrationjanai", "IllustrationJaNai models (color)")]
        [InlineData("models-illustrationjanai-bf16", "IllustrationJaNai DAT2/HAT, bf16 (NVIDIA)")]
        [InlineData("models-illustrationjanai-fp32", "IllustrationJaNai DAT2/HAT, fp32 (DirectML, older NVIDIA)")]
        [InlineData("trt-sm89", "TensorRT kernels: GeForce RTX 40 series (Ada)")]
        // a pack this version doesn't know shows its id
        [InlineData("models-from-a-newer-version", "models-from-a-newer-version")]
        public void ComponentTitles(string name, string title)
        {
            Assert.Equal(title, new ComponentItem(name, 0, false, false).Title);
            Assert.Equal(title, ComponentItem.TitleOf(name));
        }

        [Theory]
        [InlineData("models-illustrationjanai")]
        [InlineData("models-illustrationjanai-bf16")]
        [InlineData("models-illustrationjanai-fp32")]
        public void ModelPacksHaveDescriptions(string name) =>
            Assert.NotEmpty(new ComponentItem(name, 0, false, false).Description);

        static readonly BackendDevice[] Nvidia =
            [new() { Id = "112600", Name = "NVIDIA GeForce RTX 4090", ComputeCapability = "8.9" },
             new() { Id = "164787", Name = "NVIDIA GeForce RTX 3060", ComputeCapability = "8.6" }];

        // App Settings' setup check: only with DirectML chosen while an NVIDIA GPU is usable.
        [Theory(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        [InlineData("DirectML", "cuda", "164787", "CUDA is much faster on NVIDIA GeForce RTX 3060.")]
        [InlineData("DirectML", "tensorrt-rtx", "999", "CUDA is much faster on NVIDIA GeForce RTX 4090.")]
        [InlineData("DirectML", "cuda", null, "CUDA is much faster on NVIDIA GeForce RTX 4090.")]
        [InlineData("Auto", "cuda", "112600", null)]
        [InlineData("CUDA", "cuda", "112600", null)]
        [InlineData("DirectML", "directml", "112600", null)]
        [InlineData("DirectML", null, "112600", null)]
        public void FasterBackendHint(string choice, string? nvidiaBackend, string? selected, string? hint) =>
            Assert.Equal(hint, UpscaleBackends.FasterBackendHint(choice, Nvidia, nvidiaBackend, selected));

        [Fact]
        public void NoHintWithoutAnNvidiaGpu()
        {
            Assert.Null(UpscaleBackends.FasterBackendHint("DirectML", [], "cuda", null));
            Assert.Null(UpscaleBackends.FasterBackendHint("DirectML", null, "cuda", null));
        }

        [Theory(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        [InlineData("Auto", true, false, false)]
        [InlineData("CUDA", false, true, false)]
        [InlineData("TensorRT", false, true, false)]
        [InlineData("TensorRT-RTX", false, true, false)]
        [InlineData("DirectML", false, false, true)]
        // An older version reading a value it doesn't know shows Auto.
        [InlineData("SomethingNew", true, false, false)]
        public void ToggleButtons(string saved, bool auto, bool cuda, bool dml)
        {
            var vm = new MainWindowViewModel { UpscaleBackend = saved };
            Assert.Equal(new[] { auto, cuda, dml }, new[] { vm.AutoBackendSelected, vm.CudaBackendSelected, vm.DirectMlBackendSelected });
            // the Engine fallback row is CUDA's
            Assert.Equal(cuda, vm.ShowEngineFallback);
        }

        [Theory(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        [InlineData("TensorRT", false, true, false)]
        [InlineData("TensorRT-RTX", false, false, true)]
        [InlineData("CUDA", true, false, false)]
        public void TheEngineFallbackFollowsTheSavedBackend(string saved, bool auto, bool trt, bool rtx)
        {
            var vm = new MainWindowViewModel { UpscaleBackend = saved };
            Assert.Equal(new[] { auto, trt, rtx }, new[] { vm.FallbackAutoSelected, vm.FallbackTensorRtSelected, vm.FallbackTensorRtRtxSelected });
        }

        // The choice is saved as a plain string. The backends saved before CUDA load as CUDA with that
        // engine fallback, and are saved as CUDA; the others load unchanged.
        [Theory]
        [InlineData("TensorRT-RTX", "CUDA", "TensorRT-RTX")]
        [InlineData("TensorRT", "CUDA", "TensorRT")]
        [InlineData("CUDA", "CUDA", "Auto")]
        [InlineData("DirectML", "DirectML", "Auto")]
        [InlineData("Auto", "Auto", "Auto")]
        [InlineData("Vulkan", "Vulkan", "Auto")]
        public void TheSavedChoiceLoads(string choice, string backend, string fallback)
        {
            var saved = JObject.Parse(File.ReadAllText(NewtonsoftJsonSuspensionDriver.DefaultStatePath));
            saved["UpscaleBackend"] = choice;

            var state = Assert.IsType<MainWindowViewModel>(
                JsonConvert.DeserializeObject<object>(saved.ToString(), NewtonsoftJsonSuspensionDriver.Settings));

            Assert.Equal(backend, state.UpscaleBackend);
            Assert.Equal(fallback, state.CudaFallback);

            // saved as it loaded (a view model with a backend service, as the app saves it)
            var vm = new MainWindowViewModel(new FakeBackendService([])) { UpscaleBackend = choice };
            var resaved = JObject.Parse(JsonConvert.SerializeObject(vm, NewtonsoftJsonSuspensionDriver.Settings));
            Assert.Equal(backend, (string?)resaved["UpscaleBackend"]);
            Assert.Equal(fallback, (string?)resaved["CudaFallback"]);
        }

        // A state saved with both (this version) loads as saved, whichever comes first.
        [Fact]
        public void ASavedEngineFallbackLoads()
        {
            var saved = JObject.Parse(File.ReadAllText(NewtonsoftJsonSuspensionDriver.DefaultStatePath));
            saved["CudaFallback"] = "TensorRT-RTX";
            saved["UpscaleBackend"] = "CUDA";
            var state = Assert.IsType<MainWindowViewModel>(
                JsonConvert.DeserializeObject<object>(saved.ToString(), NewtonsoftJsonSuspensionDriver.Settings));
            Assert.Equal(("CUDA", "TensorRT-RTX"), (state.UpscaleBackend, state.CudaFallback));
        }

        // The status bar's warning for the CLI's BACKEND_FALLBACK lines (the full line is its tooltip).
        [Theory]
        [InlineData("TensorRT-RTX failed (aji_trtrtx.dll: not found); using TensorRT instead", "TensorRT-RTX failed; using TensorRT")]
        [InlineData("TensorRT-RTX failed for 4x_Model_fp32 (build failed (no fp32 GEMM)); using TensorRT for it", "TensorRT-RTX failed for 4x_Model_fp32; using TensorRT")]
        [InlineData("CUDA failed for 4x_Model_fp16 (the native kernels can't run this model (op X); this build has no TensorRT); using DirectML for it", "CUDA failed for 4x_Model_fp16; using DirectML")]
        [InlineData("NVIDIA GeForce RTX 2080 (compute 7.5) needs the TensorRT component (install it from Components); the built-in CUDA kernels need compute 8.0+; using DirectML instead", "CUDA needs TensorRT here; using DirectML")]
        // model names with spaces, and reasons with parentheses of their own
        [InlineData("CUDA failed for 4x My Model (v2) fp16 (the native kernels can't run this model (op X)); using DirectML for it", "CUDA failed for 4x My Model (v2) fp16; using DirectML")]
        [InlineData("TensorRT-RTX failed for my model (build failed); using TensorRT for it", "TensorRT-RTX failed for my model; using TensorRT")]
        [InlineData("something new", "something new")]
        public void BackendFallbackSummaries(string line, string summary) =>
            Assert.Equal(summary, UpscaleBackends.BackendFallbackSummary(line));

        // Native kernels off runs the backend with AJI_NATIVE=off; on leaves the environment alone.
        [Fact]
        public void NativeKernelsOffSetsAjiNative()
        {
            var off = new Dictionary<string, string?>();
            UpscaleBackends.ApplyNativeKernels(off, useNative: false);
            Assert.Equal("off", off["AJI_NATIVE"]);

            var on = new Dictionary<string, string?> { ["AJI_NATIVE"] = "0" };
            UpscaleBackends.ApplyNativeKernels(on, useNative: true);
            Assert.Equal("0", on["AJI_NATIVE"]);
            var none = new Dictionary<string, string?>();
            UpscaleBackends.ApplyNativeKernels(none, useNative: true);
            Assert.False(none.ContainsKey("AJI_NATIVE"));
        }

        // A state saved before the setting existed has native kernels on; a saved choice loads.
        [Theory]
        [InlineData(null, true)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        public void TheNativeKernelsChoiceLoads(bool? saved, bool expected)
        {
            var state = JObject.Parse(File.ReadAllText(NewtonsoftJsonSuspensionDriver.DefaultStatePath));
            state.Remove("UseNativeKernels");
            if (saved is bool s)
            {
                state["UseNativeKernels"] = s;
            }

            var vm = Assert.IsType<MainWindowViewModel>(
                JsonConvert.DeserializeObject<object>(state.ToString(), NewtonsoftJsonSuspensionDriver.Settings));

            Assert.Equal(expected, vm.UseNativeKernels);
        }

        // The CLI's run line (a plain line in GUI mode), as mangajanai_upscale 0.10 prints it.
        [Theory]
        [InlineData("Upscaling with CUDA on NVIDIA GeForce RTX 4090", "CUDA", "NVIDIA GeForce RTX 4090")]
        [InlineData("Upscaling with CUDA (TensorRT-RTX) on NVIDIA GeForce RTX 4090", "CUDA (TensorRT-RTX)", "NVIDIA GeForce RTX 4090")]
        [InlineData("Upscaling with DirectML on NVIDIA GeForce RTX 2080 SUPER", "DirectML", "NVIDIA GeForce RTX 2080 SUPER")]
        public void RunLines(string line, string backend, string gpu) =>
            Assert.Equal((backend, gpu), UpscaleBackends.RunLine(line));

        [Fact]
        public void OtherLinesAreNoRunLine() => Assert.Null(UpscaleBackends.RunLine("BACKEND_FALLBACK x"));

        // Auto ran as --backend auto, and the CLI started on DirectML though CUDA listed the devices:
        // App Settings says so, until a run starts on CUDA again.
        [Fact(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        public void ARunOnDirectMlUnderAutoIsShown()
        {
            var rtx = new BackendDevice { Id = "1", Name = "NVIDIA GeForce RTX 3080", ComputeCapability = "8.6" };
            var vm = new MainWindowViewModel(new FakeBackendService([])) { UpscaleBackend = UpscaleBackends.Auto };
            vm.UseDeviceList(UpscaleBackends.CliCuda, [rtx]);
            Assert.Equal("Using CUDA.", vm.DeviceStatusText);

            vm.OnRunLine("Upscaling with DirectML on NVIDIA GeForce RTX 3080");
            Assert.Equal("Using DirectML on NVIDIA GeForce RTX 3080: the last upscale couldn't start on CUDA.", vm.DeviceStatusText);

            vm.OnRunLine("Upscaling with CUDA on NVIDIA GeForce RTX 3080");
            Assert.Equal("Using CUDA.", vm.DeviceStatusText);
        }
    }
}
