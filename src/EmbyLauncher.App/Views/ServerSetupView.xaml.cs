using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

/// <summary>
/// Integrates the standalone server setup flow into the main application shell.
/// Masked password boxes stay in sync with the view model without exposing
/// plaintext through bindings, matching SetupView's pattern.
/// </summary>
public partial class ServerSetupView : UserControl
{
    private ServerSetupViewModel? _vm;
    private bool _syncing;
    private ServerSetupStep _lastStep;

    public ServerSetupView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnPropertyChanged;
            _vm = e.NewValue as ServerSetupViewModel;
            if (_vm is null) return;
            _vm.PropertyChanged += OnPropertyChanged;
            _lastStep = _vm.Step;
            Sync();
        };
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        if (e.PropertyName == nameof(ServerSetupViewModel.Password)) Sync(PasswordBox, _vm.Password);
        else if (e.PropertyName == nameof(ServerSetupViewModel.ConfirmPassword)) Sync(ConfirmBox, _vm.ConfirmPassword);
        else if (e.PropertyName == nameof(ServerSetupViewModel.Step) && _vm.Step != _lastStep)
        {
            _lastStep = _vm.Step;
            if (App.Settings?.Current.Display.AnimationsEnabled ?? true)
                ContentPanel.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
            Sync();
        }
    }

    private void Sync()
    {
        if (_vm is null) return;
        Sync(PasswordBox, _vm.Password);
        Sync(ConfirmBox, _vm.ConfirmPassword);
    }

    private static void Sync(PasswordBox box, string value)
    {
        if (box.Password == value) return;
        box.Password = value;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _vm is null) return;
        _syncing = true;
        try { _vm.Password = PasswordBox.Password; }
        finally { _syncing = false; }
    }

    private void OnConfirmChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _vm is null) return;
        _syncing = true;
        try { _vm.ConfirmPassword = ConfirmBox.Password; }
        finally { _syncing = false; }
    }
}
