using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

/// <summary>
/// PasswordBox does not support data binding (by design, so the plaintext
/// password is never exposed through the binding engine). The code-behind
/// keeps the masked boxes in sync with the view model, guarding against
/// re-entrant updates, and applies the subtle step transition animation.
/// </summary>
public partial class SetupView : UserControl
{
    private SetupViewModel? _viewModel;
    private bool _syncing;
    private SetupStep _lastStep;

    public SetupView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = DataContext as SetupViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _lastStep = _viewModel.Step;
            SyncAll();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null) return;
        switch (e.PropertyName)
        {
            case nameof(SetupViewModel.Password):
                Sync(WizardPasswordBox, _viewModel.Password);
                Sync(WizardPasswordTextBox, _viewModel.Password);
                break;
            case nameof(SetupViewModel.ApiKey):
                Sync(ApiKeyBox, _viewModel.ApiKey);
                Sync(ApiKeyTextBox, _viewModel.ApiKey);
                break;
            case nameof(SetupViewModel.AccessToken):
                Sync(TokenBox, _viewModel.AccessToken);
                Sync(AccessTokenTextBox, _viewModel.AccessToken);
                break;
            case nameof(SetupViewModel.ConnectPassword):
                Sync(ConnectPasswordBox, _viewModel.ConnectPassword);
                break;
            case nameof(SetupViewModel.ShowPassword):
                if (_viewModel.ShowPassword)
                    TransferFocus(WizardPasswordBox, WizardPasswordTextBox, () => _viewModel!.Password);
                else
                    TransferFocus(WizardPasswordTextBox, WizardPasswordBox, () => _viewModel!.Password);
                break;
            case nameof(SetupViewModel.ShowApiKey):
                if (_viewModel.ShowApiKey)
                    TransferFocus(ApiKeyBox, ApiKeyTextBox, () => _viewModel!.ApiKey);
                else
                    TransferFocus(ApiKeyTextBox, ApiKeyBox, () => _viewModel!.ApiKey);
                break;
            case nameof(SetupViewModel.ShowAccessToken):
                if (_viewModel.ShowAccessToken)
                    TransferFocus(TokenBox, AccessTokenTextBox, () => _viewModel!.AccessToken);
                else
                    TransferFocus(AccessTokenTextBox, TokenBox, () => _viewModel!.AccessToken);
                break;
            case nameof(SetupViewModel.Step):
                if (_viewModel.Step != _lastStep)
                {
                    _lastStep = _viewModel.Step;
                    AnimateStepChange();
                    SyncAll();
                    if (_viewModel.Step == SetupStep.SignIn && _viewModel.IsPasswordMode)
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (string.IsNullOrWhiteSpace(_viewModel.Username))
                                WizardUsernameTextBox.Focus();
                            else if (!_viewModel.ShowPassword)
                                WizardPasswordBox.Focus();
                            else
                                WizardPasswordTextBox.Focus();
                        }), System.Windows.Threading.DispatcherPriority.Loaded);
                }
                break;
        }
    }

    private void SyncAll()
    {
        if (_viewModel is null) return;
        Sync(WizardPasswordBox, _viewModel.Password);
        Sync(WizardPasswordTextBox, _viewModel.Password);
        Sync(ApiKeyBox, _viewModel.ApiKey);
        Sync(ApiKeyTextBox, _viewModel.ApiKey);
        Sync(TokenBox, _viewModel.AccessToken);
        Sync(AccessTokenTextBox, _viewModel.AccessToken);
        Sync(ConnectPasswordBox, _viewModel.ConnectPassword);
    }

    /// <summary>
    /// Keep the masked and plain views of a secret in sync while preserving
    /// focus and caret position when the user toggles Show/Hide.
    /// </summary>
    private void TransferFocus(Control from, Control to, Func<string> value)
    {
        var caret = value().Length;
        if (from is TextBox plain)
            caret = plain.SelectionStart;

        if (to is PasswordBox maskedTarget) Sync(maskedTarget, value());
        else if (to is TextBox textTarget) Sync(textTarget, value());
        caret = Math.Clamp(caret, 0, value().Length);
        // Defer focus restoration until after the Show/Hide button finishes
        // its own click/focus handling so typing continues in the field.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!to.IsLoaded) return;
            to.Focus();
            if (to is TextBox targetPlain)
                targetPlain.Select(caret, 0);
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void AnimateStepChange()
    {
        var animationsEnabled = App.Settings?.Current.Display.AnimationsEnabled ?? true;
        if (!animationsEnabled || WizardContent is null) return;
        WizardContent.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
    }

    private void Sync(PasswordBox box, string value)
    {
        if (box is null || _syncing || box.Password == value) return;
        _syncing = true;
        try { box.Password = value; }
        finally { _syncing = false; }
    }

    private static void Sync(TextBox box, string value)
    {
        if (box is null || box.Text == value) return;
        box.Text = value;
    }

    private void WizardPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _viewModel is null) return;
        _syncing = true;
        try { _viewModel.Password = WizardPasswordBox.Password; }
        finally { _syncing = false; }
    }

    private void ApiKeyBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _viewModel is null) return;
        _syncing = true;
        try { _viewModel.ApiKey = ApiKeyBox.Password; }
        finally { _syncing = false; }
    }

    private void TokenBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _viewModel is null) return;
        _syncing = true;
        try { _viewModel.AccessToken = TokenBox.Password; }
        finally { _syncing = false; }
    }

    private void ConnectPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _viewModel is null) return;
        _syncing = true;
        try { _viewModel.ConnectPassword = ConnectPasswordBox.Password; }
        finally { _syncing = false; }
    }

    /// <summary>Enter submits the sign-in form from any field.</summary>
    private void SignInField_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _viewModel is null || !_viewModel.IsIdle) return;
        if (_viewModel.IsSignInStep)
        {
            _viewModel.WizardSignInCommand.Execute(null);
            e.Handled = true;
        }
        else if (_viewModel.IsEmbyConnectSignInStep)
        {
            _viewModel.ConnectSignInCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Enter continues from the manual server address field.</summary>
    private void ManualAddress_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel is { IsIdle: true, IsManualAddressStep: true })
        {
            _viewModel.ManualContinueCommand.Execute(null);
            e.Handled = true;
        }
    }
}
