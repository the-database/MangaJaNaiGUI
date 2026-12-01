using MangaJaNaiConverterGui.Drivers;
using ReactiveUI;

namespace MangaJaNaiConverterGui.Services
{
    public class SuspensionDriverService(IBackendService backendService) : ISuspensionDriverService
    {
        private readonly IUnsafeSuspensionDriver _driver = new NewtonsoftJsonSuspensionDriver(backendService.AppStatePath);
        public IUnsafeSuspensionDriver SuspensionDriver => _driver;
    }
}
