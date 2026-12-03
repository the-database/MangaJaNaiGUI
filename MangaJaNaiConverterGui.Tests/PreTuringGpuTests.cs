using MangaJaNaiConverterGui.Services;
using MangaJaNaiConverterGui.ViewModels;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace MangaJaNaiConverterGui.Tests
{
    // NVIDIA GPUs older than Turing (compute capability below 7.5: GTX 10 series, Volta) can't run
    // CUDA (the shipped TensorRT, TensorRT-RTX, or the built-in kernels), so they count as no NVIDIA
    // GPU there and get DirectML (the-database/VideoJaNai#70). Turing (RTX 20 / GTX 16 series) runs
    // CUDA only with TensorRT; RTX 30 and newer run the built-in kernels without it. The GPU lists
    // are injected; no such card is needed.
    public class PreTuringGpuTests
    {
        const string Gtx1080Name = "NVIDIA GeForce GTX 1080";
        static readonly BackendDevice Gtx1080 = new() { Id = "65792", Name = Gtx1080Name, ComputeCapability = "6.1" };
        static readonly BackendDevice Rtx3080 = new() { Id = "131328", Name = "NVIDIA GeForce RTX 3080", ComputeCapability = "8.6" };
        static readonly BackendDevice Rtx2080 = new() { Id = "131072", Name = "NVIDIA GeForce RTX 2080", ComputeCapability = "7.5" };

        static readonly CudaRuntime Everything = new(TensorRt: true, TensorRtRtx: true, Native: true);
        static readonly CudaRuntime NoTensorRt = new(TensorRt: false, TensorRtRtx: false, Native: true);

        const string Gtx1080Message =
            "CUDA needs an NVIDIA GeForce RTX 20 / GTX 16 series or newer GPU (compute capability 7.5+), " +
            "and NVIDIA GeForce GTX 1080 (compute 6.1) is older. Choose DirectML in App Settings, which runs on this GPU.";

        const string Rtx2080Message =
            "NVIDIA GeForce RTX 2080 needs the TensorRT component for CUDA: the built-in CUDA kernels need an RTX 30 series or newer GPU. " +
            "Install it from App Settings > Components, or choose DirectML.";

        [Theory]
        [InlineData("5.2", false)]
        [InlineData("6.1", false)]
        [InlineData("7.0", false)] // Volta
        [InlineData("7.2", false)]
        [InlineData("7.5", true)]  // Turing: RTX 20 / GTX 16
        [InlineData("8.6", true)]
        [InlineData("12.0", true)]
        [InlineData("13.0", true)] // newer than the builder packs: the PTX fallback
        [InlineData(null, true)]   // unknown (an older backend): the backend decides
        [InlineData("junk", true)]
        public void TensorRtNeedsComputeCapability75(string? cc, bool capable) =>
            Assert.Equal(capable, GpuSupport.TensorRtCapable(cc));

        [Fact]
        public void TheThresholdIsTuring() => Assert.Equal((7, 5), GpuSupport.TrtMinComputeCapability);

        // The updater's view (NVML): an old GPU alone is no NVIDIA GPU; next to a new one it's left out.
        [Fact]
        public void AnOldGpuAloneIsNoNvidiaGpu()
        {
            var s = GpuSupport.Summarize([new(Gtx1080Name, 6, 1)]);
            Assert.Equal((false, "", "", "NVIDIA GeForce GTX 1080 (compute 6.1)"), s);
        }

        [Fact]
        public void AnOldGpuNextToANewOneIsLeftOut()
        {
            var s = GpuSupport.Summarize([new(Gtx1080Name, 6, 1), new("NVIDIA GeForce RTX 3080", 8, 6), new("Tesla V100", 7, 0)]);
            Assert.Equal((true, "sm86", "NVIDIA GeForce RTX 3080", "NVIDIA GeForce GTX 1080 (compute 6.1) + Tesla V100 (compute 7.0)"), s);
        }

        [Fact]
        public void NewGpusAreAllReported()
        {
            var s = GpuSupport.Summarize([new("NVIDIA GeForce RTX 5090", 12, 0), new("NVIDIA GeForce RTX 2060", 7, 5), new("NVIDIA GeForce RTX 5080", 12, 0)]);
            Assert.Equal((true, "sm120, sm75", "NVIDIA GeForce RTX 5090 + NVIDIA GeForce RTX 2060 + NVIDIA GeForce RTX 5080", ""), s);
            Assert.Equal((false, "", "", ""), GpuSupport.Summarize([]));
        }

        // The PTX fallback is for generations newer than the packs, which the old ones never reach.
        [Fact]
        public void BuilderPacksFallBackToPtxForNewGenerationsOnly()
        {
            string[] published = ["trt-runtime", "trt-sm75", "trt-sm86", "trt-sm120", "trt-ptx"];
            Assert.Equal(["trt-sm86", "trt-ptx"], GpuSupport.BuilderPacks(published, "sm86, sm130"));
            Assert.Equal(["trt-sm120", "trt-sm75"], GpuSupport.BuilderPacks(published, "sm120, sm75, sm120"));
            var (_, sm, _, _) = GpuSupport.Summarize([new(Gtx1080Name, 6, 1)]);
            Assert.Empty(GpuSupport.BuilderPacks(published, sm));
        }

        // CUDA's state per GPU: engines from 7.5, the built-in kernels alone from 8.0.
        [Theory]
        [InlineData("6.1", true, true, CudaState.TooOld)]
        [InlineData("6.1", false, true, CudaState.TooOld)]
        [InlineData("7.5", true, true, CudaState.Full)]
        [InlineData("7.5", false, true, CudaState.NeedsTensorRt)]
        [InlineData("8.0", false, true, CudaState.NativeOnly)]
        [InlineData("8.6", false, true, CudaState.NativeOnly)]
        [InlineData("12.0", false, true, CudaState.NativeOnly)]
        [InlineData("8.6", true, true, CudaState.Full)]
        [InlineData("8.6", false, false, CudaState.NeedsTensorRt)] // no built-in kernels beside libaji
        [InlineData(null, true, true, CudaState.Full)]              // unknown: as before
        [InlineData(null, false, true, CudaState.NeedsTensorRt)]
        public void CudaStates(string? cc, bool engines, bool native, CudaState state) =>
            Assert.Equal(state, GpuSupport.CudaStateOf(cc, engines, native));

        [Fact]
        public void CudaMinimumFollowsWhatsInstalled()
        {
            Assert.Equal((7, 5), GpuSupport.CudaMinComputeCapability(true, true));
            Assert.Equal((8, 0), GpuSupport.CudaMinComputeCapability(false, true));
            Assert.Null(GpuSupport.CudaMinComputeCapability(false, false));
        }

        // Which engines CUDA has on a GPU, per engine fallback (Windows): TensorRT's fallback needs
        // TensorRT; TensorRT-RTX's either; Auto TensorRT, or TensorRT-RTX where it's the default.
        [Theory]
        [InlineData(true, false, "Auto", "8.6", true)]
        [InlineData(false, true, "Auto", "8.6", true)]   // RTX is the default on consumer Ampere
        [InlineData(false, true, "Auto", "8.0", false)]  // not on A100
        [InlineData(false, true, "TensorRT", "8.6", false)]
        [InlineData(true, false, "TensorRT-RTX", "8.6", true)] // falls back to TensorRT
        [InlineData(false, true, "TensorRT-RTX", "8.0", true)]
        [InlineData(false, false, "Auto", "8.6", false)]
        public void EnginesPerFallback(bool trt, bool rtx, string fallback, string cc, bool engines) =>
            Assert.Equal(engines, new CudaRuntime(trt, rtx, true).EnginesFor(fallback, cc, windows: true));

        [Fact]
        public void LinuxEnginesAreTensorRt()
        {
            Assert.False(new CudaRuntime(false, true, true).EnginesFor("Auto", "8.6", windows: false));
            Assert.True(new CudaRuntime(true, false, true).EnginesFor("TensorRT-RTX", "8.6", windows: false));
        }

        // The app's view (--list-devices): CUDA and TensorRT-RTX lists lose the old GPUs.
        [Theory]
        [InlineData("cuda")]
        [InlineData("tensorrt")]
        [InlineData("tensorrt-rtx")]
        public void CudaDeviceListsDropOldGpus(string backend)
        {
            var (usable, unusable) = UpscaleBackends.SplitDevices(backend, [Gtx1080, Rtx3080], Everything, "Auto", windows: true);
            Assert.Equal([Rtx3080], usable);
            Assert.Equal([Gtx1080], unusable);
        }

        // Without TensorRT, CUDA's list loses the RTX 20 / GTX 16 series too.
        [Fact]
        public void WithoutTensorRtCudaDropsTuring()
        {
            var (usable, unusable) = UpscaleBackends.SplitDevices(UpscaleBackends.CliCuda, [Rtx2080, Rtx3080], NoTensorRt, "Auto", windows: true);
            Assert.Equal([Rtx3080], usable);
            Assert.Equal([Rtx2080], unusable);
            Assert.Equal([Rtx2080], UpscaleBackends.NeedingTensorRt(unusable, NoTensorRt, "Auto", windows: true));
        }

        [Fact]
        public void DirectMlKeepsEveryGpu()
        {
            var dml = new BackendDevice { Id = "65792", Name = Gtx1080Name };
            var (usable, unusable) = UpscaleBackends.SplitDevices(UpscaleBackends.CliDirectMl, [dml, Rtx3080], NoTensorRt, "Auto", windows: true);
            Assert.Equal([dml, Rtx3080], usable);
            Assert.Empty(unusable);
        }

        [Theory]
        [InlineData("CUDA", true, Gtx1080Message)]
        [InlineData("TensorRT-RTX", true, Gtx1080Message)] // saved before CUDA
        [InlineData("Auto", true, null)]   // Windows: DirectML takes over
        [InlineData("DirectML", true, null)]
        [InlineData("Auto", false,
            "CUDA needs an NVIDIA GeForce RTX 20 / GTX 16 series or newer GPU (compute capability 7.5+), " +
            "and NVIDIA GeForce GTX 1080 (compute 6.1) is older. On Linux, MangaJaNai GUI runs on CUDA only, so it can't upscale on this GPU.")]
        public void ForcedCudaOnAnOldGpuSaysWhy(string choice, bool windows, string? message) =>
            Assert.Equal(message, UpscaleBackends.UnusableGpuMessage(choice, "Auto", [Gtx1080], Everything, windows));

        [Theory]
        [InlineData("CUDA", true, AppImageTensorRt.NotAppImage, Rtx2080Message)]
        [InlineData("Auto", true, AppImageTensorRt.NotAppImage, null)]
        [InlineData("Auto", false, AppImageTensorRt.NotAppImage,
            "NVIDIA GeForce RTX 2080 needs the TensorRT component for CUDA: the built-in CUDA kernels need an RTX 30 series or newer GPU. " +
            "Install it from App Settings > Components.")]
        // The AppImage: what its first-launch install is doing (an RTX 20 alone gets TensorRT even
        // when it's turned down, so it's never "declined" there).
        [InlineData("Auto", false, AppImageTensorRt.Downloading,
            "NVIDIA GeForce RTX 2080 needs the TensorRT component for CUDA: the built-in CUDA kernels need an RTX 30 series or newer GPU. " +
            "It's still downloading; restart MangaJaNai GUI once it's done.")]
        [InlineData("Auto", false, AppImageTensorRt.DownloadFailed,
            "NVIDIA GeForce RTX 2080 needs the TensorRT component for CUDA: the built-in CUDA kernels need an RTX 30 series or newer GPU. " +
            "It failed to download (offline?); it tries again on the next launch.")]
        public void CudaOnTuringWithoutTensorRtSaysWhy(string choice, bool windows, AppImageTensorRt appImage, string? message) =>
            Assert.Equal(message, UpscaleBackends.UnusableGpuMessage(choice, "Auto", [Rtx2080], NoTensorRt, windows, appImage));

        [Fact]
        public void NoUnusableGpuNoMessage() => Assert.Null(UpscaleBackends.UnusableGpuMessage("CUDA", "Auto", [], Everything, true));

        [Fact]
        public void AutoOnTuringWithoutTensorRtSaysWhyItUsesDirectMl()
        {
            Assert.Equal("Using DirectML. NVIDIA GeForce RTX 2080 needs the TensorRT component for CUDA: the built-in CUDA kernels " +
                         "need an RTX 30 series or newer GPU. Install it from App Settings > Components to upscale on CUDA.",
                UpscaleBackends.AutoDirectMlNote([Rtx2080], NoTensorRt, "Auto", windows: true));
            Assert.Null(UpscaleBackends.AutoDirectMlNote([Gtx1080], NoTensorRt, "Auto", windows: true)); // too old: no note
            Assert.Null(UpscaleBackends.AutoDirectMlNote([Rtx2080], NoTensorRt, "Auto", windows: false));
        }

        [Theory]
        [InlineData(true, AppImageTensorRt.NotAppImage, "CUDA runs on its built-in kernels. TensorRT is optional, only needed for custom models they can't run; with Auto, those run on DirectML. Add it from Components if you need it.")]
        [InlineData(false, AppImageTensorRt.NotAppImage, "CUDA runs on its built-in kernels. TensorRT is optional, only needed for custom models they can't run. Add it from Components if you need it.")]
        [InlineData(false, AppImageTensorRt.Declined, "CUDA runs on its built-in kernels. TensorRT is optional, only needed for custom models they can't run. Run the AppImage with --tensorrt to add it.")]
        [InlineData(false, AppImageTensorRt.Downloading, "CUDA runs on its built-in kernels. TensorRT is optional, only needed for custom models they can't run. It's still downloading; restart MangaJaNai GUI once it's done.")]
        [InlineData(false, AppImageTensorRt.Missing, "CUDA runs on its built-in kernels. TensorRT is optional, only needed for custom models they can't run. It installs on the next launch.")]
        public void NativeOnlyNotes(bool directMl, AppImageTensorRt appImage, string note) =>
            Assert.Equal(note, UpscaleBackends.NativeOnlyNote(directMl, windows: directMl, appImage));

        [Theory]
        [InlineData(false, "", "", "", true, "No NVIDIA GPU detected — using the built-in DirectML engine.")]
        [InlineData(false, "", "", "NVIDIA GeForce GTX 1080 (compute 6.1)", true,
            "NVIDIA GeForce GTX 1080 (compute 6.1) is too old for CUDA (it needs an RTX 20 / GTX 16 series or newer) — using the built-in DirectML engine.")]
        [InlineData(false, "", "", "NVIDIA GeForce GTX 1080 (compute 6.1)", false,
            "NVIDIA GeForce GTX 1080 (compute 6.1) is too old for CUDA (it needs an RTX 20 / GTX 16 series or newer). On Linux, MangaJaNai GUI needs one (CUDA).")]
        [InlineData(true, "NVIDIA GeForce RTX 3080", "sm86", "NVIDIA GeForce GTX 1080 (compute 6.1)", true,
            "NVIDIA GeForce RTX 3080 (sm86). NVIDIA GeForce GTX 1080 (compute 6.1) is too old for CUDA (it needs an RTX 20 / GTX 16 series or newer), so CUDA leaves it out.")]
        [InlineData(true, "NVIDIA GeForce RTX 3080", "sm86", "", true, "NVIDIA GeForce RTX 3080 (sm86)")]
        public void AppSettingsSaysWhichGpuCudaUses(bool nvidia, string name, string sm, string unsupported, bool windows, string text) =>
            Assert.Equal(text, MainWindowViewModel.GpuStatus(nvidia, name, sm, unsupported, windows));

        static MainWindowViewModel Vm(string choice, bool tensorRt = true) =>
            new(new FakeBackendService([]) { IsTensorRtRuntimeInstalled = tensorRt }) { UpscaleBackend = choice };

        // CUDA chosen on a PC whose only NVIDIA GPU is old: no device, and the plain reason.
        [Fact(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        public void ChosenCudaOnAnOldGpuListsNoDeviceAndSaysWhy()
        {
            var vm = Vm(UpscaleBackends.Cuda);
            vm.UseDeviceList(UpscaleBackends.CliCuda, [Gtx1080]);
            Assert.Empty(vm.DeviceList);
            Assert.Equal(Gtx1080Message, vm.DeviceStatusText);
        }

        // The TensorRT-RTX fallback (its component missing) on an old GPU: the GPU is the reason, not the component.
        [Fact(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        public void TheTensorRtRtxFallbackOnAnOldGpuSaysWhyBeforeAskingForComponents()
        {
            var vm = Vm(UpscaleBackends.TensorRtRtx);
            vm.UseDeviceList(UpscaleBackends.CliCuda, [], [Gtx1080]);
            Assert.Equal(Gtx1080Message, vm.DeviceStatusText);
        }

        // A mixed PC: CUDA runs on the new GPU only.
        [Fact(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        public void ChosenCudaOnAMixedPcUsesTheNewGpu()
        {
            var vm = Vm(UpscaleBackends.Cuda);
            vm.UseDeviceList(UpscaleBackends.CliCuda, [Gtx1080, Rtx3080]);
            Assert.Equal(["NVIDIA GeForce RTX 3080"], vm.DeviceList);
            Assert.Equal("Using CUDA.", vm.DeviceStatusText);
            Assert.False(vm.ShowCudaNote);
        }

        // Auto went on to DirectML for the old GPU (RefreshDevices passes what CUDA dropped).
        [Fact(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        public void AutoOnAnOldGpuUsesDirectMl()
        {
            var vm = Vm(UpscaleBackends.Auto);
            var dml = new BackendDevice { Id = "65792", Name = Gtx1080Name };
            vm.UseDeviceList(UpscaleBackends.CliDirectMl, [dml], [Gtx1080]);
            Assert.Equal([Gtx1080Name], vm.DeviceList);
            Assert.Equal("Using DirectML.", vm.DeviceStatusText);
            Assert.Null(vm.BackendSetupHint); // no "CUDA is much faster" for a GPU it can't run on
        }

        // CUDA without TensorRT on an RTX 30: the built-in kernels alone. App Settings says so, and
        // the native kernels setting can't be turned off (there's nothing else to run).
        [Theory(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        [InlineData("CUDA", "CUDA runs on its built-in kernels. TensorRT is optional, only needed for custom models they can't run. Add it from Components if you need it.")]
        [InlineData("Auto", "CUDA runs on its built-in kernels. TensorRT is optional, only needed for custom models they can't run; with Auto, those run on DirectML. Add it from Components if you need it.")]
        public void NativeOnlySaysSoAndKeepsNativeOn(string choice, string note)
        {
            var vm = Vm(choice, tensorRt: false);
            vm.UseDeviceList(UpscaleBackends.CliCuda, [Rtx3080]);
            Assert.Equal(["NVIDIA GeForce RTX 3080"], vm.DeviceList);
            Assert.True(vm.CudaNativeOnly);
            Assert.True(vm.ShowCudaNote);
            Assert.Equal(note, vm.CudaNoteText);
            Assert.False(vm.NativeKernelsSettingEnabled);
        }

        [Fact(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        public void WithTensorRtThereIsNoNote()
        {
            var vm = Vm(UpscaleBackends.Cuda);
            vm.UseDeviceList(UpscaleBackends.CliCuda, [Rtx3080]);
            Assert.False(vm.CudaNativeOnly);
            Assert.Equal("", vm.CudaNoteText);
            Assert.True(vm.NativeKernelsSettingEnabled);
        }

        // CUDA chosen on an RTX 20 without TensorRT: no device, and how to get TensorRT.
        [Fact(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        public void ChosenCudaOnTuringWithoutTensorRtSaysToInstallIt()
        {
            var vm = Vm(UpscaleBackends.Cuda, tensorRt: false);
            vm.UseDeviceList(UpscaleBackends.CliCuda, [Rtx2080]);
            Assert.Empty(vm.DeviceList);
            Assert.Equal(Rtx2080Message, vm.DeviceStatusText);
        }

        // Auto on an RTX 20 without TensorRT: DirectML, saying why.
        [Fact(Skip = WindowsOnly.Reason, SkipType = typeof(WindowsOnly), SkipUnless = nameof(WindowsOnly.OnWindows))]
        public void AutoOnTuringWithoutTensorRtUsesDirectMlAndSaysWhy()
        {
            var vm = Vm(UpscaleBackends.Auto, tensorRt: false);
            var dml = new BackendDevice { Id = "131072", Name = "NVIDIA GeForce RTX 2080" };
            vm.UseDeviceList(UpscaleBackends.CliDirectMl, [dml], [Rtx2080]);
            Assert.Equal(["NVIDIA GeForce RTX 2080"], vm.DeviceList);
            Assert.StartsWith("Using DirectML. NVIDIA GeForce RTX 2080 needs the TensorRT component for CUDA", vm.DeviceStatusText);
        }

        // The AppImage's state, from AppRun's files: the decline mark and the --tensorrt ask (only with
        // a GPU that runs the built-in kernels, where TensorRT is off by default), its install's lock (a
        // live process) and log.
        [Fact]
        public void AppImageStateFollowsAppRunsFiles()
        {
            var dir = Directory.CreateTempSubdirectory("mjg-appimage-").FullName;
            try
            {
                bool Alive(int pid) => pid == 4242;
                // RTX 30 series and newer: off by default until asked for
                Assert.Equal(AppImageTensorRt.Declined, UpscaleBackends.AppImageTensorRtState(dir, true, Alive));
                Assert.Equal(AppImageTensorRt.Missing, UpscaleBackends.AppImageTensorRtState(dir, false, Alive));
                File.WriteAllText(Path.Combine(dir, ".tensorrt-wanted"), "");
                Assert.Equal(AppImageTensorRt.Missing, UpscaleBackends.AppImageTensorRtState(dir, true, Alive));

                File.WriteAllText(Path.Combine(dir, "fetch.log"), "MangaJaNai GUI: the pack store install failed; it runs again on the next launch.\n");
                Assert.Equal(AppImageTensorRt.DownloadFailed, UpscaleBackends.AppImageTensorRtState(dir, true, Alive));

                File.WriteAllText(Path.Combine(dir, ".fetch.lock"), "4242\n");
                Assert.Equal(AppImageTensorRt.Downloading, UpscaleBackends.AppImageTensorRtState(dir, true, Alive));
                File.WriteAllText(Path.Combine(dir, ".fetch.lock"), "17\n"); // left by a killed install
                Assert.Equal(AppImageTensorRt.DownloadFailed, UpscaleBackends.AppImageTensorRtState(dir, true, Alive));

                File.WriteAllText(Path.Combine(dir, "components.json"), "{\n  \"declined\": [\n    \"tensorrt\"\n  ]\n}\n");
                Assert.Equal(AppImageTensorRt.Declined, UpscaleBackends.AppImageTensorRtState(dir, true, Alive));
                // an RTX 20 / GTX 16 series GPU alone: AppRun installs it anyway
                Assert.Equal(AppImageTensorRt.DownloadFailed, UpscaleBackends.AppImageTensorRtState(dir, false, Alive));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        // TensorRT is installed as mangajanai_upscale decides it: its main library of the right
        // major in the pack folder, or the system's; trtexec alone doesn't count.
        [Fact]
        public void TensorRtIsInstalledAsTheCliDecides()
        {
            var dir = Directory.CreateTempSubdirectory("mjg-trt-").FullName;
            try
            {
                File.WriteAllText(Path.Combine(dir, BackendService.Exe("trtexec")), "");
                File.WriteAllText(Path.Combine(dir, OperatingSystem.IsWindows() ? "nvinfer_10.dll" : "libnvinfer.so.10"), "");
                Assert.False(BackendService.TrtInstalled(dir, () => false));
                Assert.True(BackendService.TrtInstalled(dir, () => true)); // a system TensorRT 11
                File.WriteAllText(Path.Combine(dir, BackendService.NvinferLibrary), "");
                Assert.True(BackendService.TrtInstalled(dir, () => false));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
