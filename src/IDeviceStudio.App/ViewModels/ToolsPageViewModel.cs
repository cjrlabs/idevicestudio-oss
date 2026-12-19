using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Profiles;
using Microsoft.Extensions.Logging;
using QRCoder;

namespace IDeviceStudio.App.ViewModels;

/// <summary>
/// "Tools" page. Stop iOS updates: the user installs a beta software profile on the device (guide with QR code);
/// the app shows whether one is installed and can remove it.
/// </summary>
public sealed partial class ToolsPageViewModel : PageViewModel
{
    private static readonly CompositeFormat s_blockedFormat = CompositeFormat.Parse(Strings.UpdateBlockActiveFormat);
    private static readonly CompositeFormat s_untilFormat = CompositeFormat.Parse(Strings.UpdateBlockUntilFormat);

    private readonly IUpdateBlockService _service;
    private readonly ILogger<ToolsPageViewModel> _logger;
    private DeviceItemViewModel? _watched;
    private int _version;

    public ToolsPageViewModel(DevicesViewModel devices, DriverSetupViewModel drivers, IUpdateBlockService service, IDeviceStudio.Core.Maintenance.IEraseService erase, IDeviceStudio.Core.Maintenance.IActivationService activation, ILogger<ToolsPageViewModel> logger)
    {
        Activation = new ActivationViewModel(devices, activation, logger);
        Drivers = drivers;
        Erase = new EraseViewModel(devices, erase, logger);
        _service = service;
        _logger = logger;
        devices.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DevicesViewModel.Selected))
            {
                Watch(devices.Selected);
                _ = LoadAsync();
            }
        };
        Watch(devices.Selected);
        GuideQrCode = BuildQrCode(GuideUrl);
    }

    public EraseViewModel Erase { get; }

    public ActivationViewModel Activation { get; }

    /// <summary>Apple Mobile Device Support and its service ("iTunes utility").</summary>
    public DriverSetupViewModel Drivers { get; }

    public string GuideUrl { get; } = UpdateBlockGuide.PageFor(CultureInfo.CurrentUICulture).AbsoluteUri;

    /// <summary>QR code for <see cref="GuideUrl"/>, one unit per module (quiet zone included).</summary>
    public Geometry GuideQrCode { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDevice), nameof(DeviceTitle), nameof(IsReady), nameof(NeedsTrust), nameof(ShowStatus))]
    public partial DeviceItemViewModel? Device { get; private set; }

    public bool HasDevice => Device is not null;

    public string DeviceTitle => Device?.Title ?? string.Empty;

    public bool IsReady => Device is { IsOk: true };

    public bool NeedsTrust => Device is { IsOk: false };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStatus))]
    public partial bool IsChecking { get; private set; }

    public bool ShowStatus => IsReady && !IsChecking && Error is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBlocked), nameof(StatusText), nameof(UntilText), nameof(HasUntil), nameof(ShowRemove))]
    public partial UpdateBlockProfileInfo? Profile { get; private set; }

    public bool IsBlocked => Profile is not null;

    public string StatusText => Profile is { } profile
        ? string.Format(CultureInfo.CurrentCulture, s_blockedFormat, profile.Name)
        : Strings.UpdateBlockNone;

    public string? UntilText => Profile?.RemovalDate is { } date
        ? string.Format(CultureInfo.CurrentCulture, s_untilFormat, date.ToLocalTime().ToString("D", CultureInfo.CurrentCulture))
        : null;

    public bool HasUntil => UntilText is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRemove))]
    public partial bool IsConfirmingRemove { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRemove))]
    public partial bool IsRemoving { get; private set; }

    public bool ShowRemove => IsBlocked && !IsConfirmingRemove && !IsRemoving;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowStatus))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public override void OnNavigatedTo()
    {
        _ = LoadAsync();
        if (!Drivers.IsWorking)
        {
            _ = Drivers.CheckAsync();
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private void OpenGuide()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = GuideUrl, UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception ex)
        {
            LogOpenFailed(_logger, ex);
        }
    }

    [RelayCommand]
    private void AskRemove()
    {
        Message = null;
        IsConfirmingRemove = true;
    }

    [RelayCommand]
    private void CancelRemove() => IsConfirmingRemove = false;

    [RelayCommand]
    private async Task RemoveAsync()
    {
        IsConfirmingRemove = false;
        if (Device is not { IsOk: true } device || Profile is not { } profile)
        {
            return;
        }

        IsRemoving = true;
        Error = null;
        try
        {
            await _service.RemoveAsync(device.Udid, profile).ConfigureAwait(true);
            LogRemoved(_logger);
            Message = Strings.UpdateBlockRemoved;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.McInstallException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            LogRemoveFailed(_logger, ex);
            Error = UserError.From(Strings.UpdateBlockRemoveFailed, ex);
        }
        finally
        {
            IsRemoving = false;
        }

        await LoadAsync(keepMessage: true).ConfigureAwait(true);
    }

    private async Task LoadAsync(bool keepMessage = false)
    {
        var version = ++_version;
        if (!keepMessage)
        {
            Message = null;
        }

        Error = null;
        IsConfirmingRemove = false;
        if (Device is not { IsOk: true } device)
        {
            Profile = null;
            return;
        }

        IsChecking = true;
        try
        {
            var profile = await _service.GetAsync(device.Udid).ConfigureAwait(true);
            if (version == _version)
            {
                Profile = profile;
                LogStatus(_logger, profile is not null);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.McInstallException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            if (version == _version)
            {
                LogStatusFailed(_logger, ex);
                Profile = null;
                Error = UserError.From(Strings.UpdateBlockStatusFailed, ex);
            }
        }
        finally
        {
            if (version == _version)
            {
                IsChecking = false;
            }
        }
    }

    private void Watch(DeviceItemViewModel? device)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }

        _watched = device;
        if (device is not null)
        {
            device.PropertyChanged += OnDeviceChanged;
        }

        Device = device;
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or "")
        {
            OnPropertyChanged(nameof(IsReady));
            OnPropertyChanged(nameof(NeedsTrust));
            OnPropertyChanged(nameof(ShowStatus));
            _ = LoadAsync();
        }
    }

    internal static Geometry BuildQrCode(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var matrix = data.ModuleMatrix;
            for (var y = 0; y < matrix.Count; y++)
            {
                for (var x = 0; x < matrix[y].Length; x++)
                {
                    if (matrix[y][x])
                    {
                        context.BeginFigure(new Point(x, y), isFilled: true);
                        context.LineTo(new Point(x + 1, y));
                        context.LineTo(new Point(x + 1, y + 1));
                        context.LineTo(new Point(x, y + 1));
                        context.EndFigure(isClosed: true);
                    }
                }
            }

            // Invisible corner points keep the quiet zone when the path is stretched.
            context.BeginFigure(new Point(0, 0), isFilled: false);
            context.EndFigure(isClosed: false);
            context.BeginFigure(new Point(matrix.Count, matrix.Count), isFilled: false);
            context.EndFigure(isClosed: false);
        }

        return geometry;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Update block profile installed: {Installed}")]
    private static partial void LogStatus(ILogger logger, bool installed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the profile list failed")]
    private static partial void LogStatusFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update block profile removed")]
    private static partial void LogRemoved(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the update block profile failed")]
    private static partial void LogRemoveFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Opening the guide page failed")]
    private static partial void LogOpenFailed(ILogger logger, Exception error);
}
