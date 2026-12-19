using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using IDeviceStudio.App.Settings;
using IDeviceStudio.App.Views;
using Microsoft.Extensions.DependencyInjection;

namespace IDeviceStudio.App;

public sealed partial class App : Application
{
    private readonly IServiceProvider? _services;

    // Previewer only.
    public App()
    {
    }

    public App(IServiceProvider services)
    {
        _services = services;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && _services is not null)
        {
            _services.GetRequiredService<AppSettings>().ApplyTheme();
            desktop.MainWindow = _services.GetRequiredService<MainWindow>();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
