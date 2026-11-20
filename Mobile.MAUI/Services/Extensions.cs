using Mapster;
using MapsterMapper;
using Mobile.MAUI.Helpers.Others;
using Mobile.MAUI.Interfaces;

namespace Mobile.MAUI.Services;

public static class Extensions
{
    public static IServiceCollection AddAppServices(this IServiceCollection services)
    {
        services.AddSingleton<UnsaveChangesHandlerService>();
#if ANDROID
        services.AddSingleton<Platforms.Android.ApkInstaller>();
        services.AddSingleton<AppUpdateService>(sp => new AppUpdateService(
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(100) },
            sp.GetRequiredService<Platforms.Android.ApkInstaller>(),
            AppUpdateConfiguration.ManifestUrl));
#endif
        services.AddSingleton<IInternetConnectivity, InternetConnectivity>();
        services.AddScoped<ScanService>();
        services.AddScoped<ToastifyService>();
        //services.AddScoped<ScannerLogicService>();
        services.AddScoped<ActionFactoryService>();

        services.AddSingleton<RoleService>();
        services.AddSingleton<ApiClientService>();
        services.AddSingleton<BarcodeResolver>();
        services.AddSingleton<PrinterApiClientService>();
        #region Maspter
        var config = new TypeAdapterConfig();
        MapsterConfig.RegisterMappings(config);
        services.AddSingleton<IMapper>(new Mapper(config));
        #endregion Maspter

        return services;
    }
}
