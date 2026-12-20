using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

/// <summary>
/// PasswordBox does not support data binding (by design, so the plaintext
/// password is never exposed through the binding engine). The code-behind
/// keeps the masked boxes in sync with the view model, guarding against
/// re-entrant updates.
/// </summary>
public partial class SetupView : UserControl
{
    private SetupViewModel? _viewModel;
    private bool _syncing;

    public SetupView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = DataContext as SetupViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null) return;
        switch (e.PropertyName)
        {
            case nameof(SetupViewModel.Password): Sync(PasswordBox, _viewModel.Password); break;
            case nameof(SetupViewModel.ApiKey): Sync(ApiKeyBox, _viewModel.ApiKey); break;
            case nameof(SetupViewModel.AccessToken): Sync(TokenBox, _viewModel.AccessToken); break;
            case nameof(SetupViewModel.ConnectPassword): Sync(ConnectPasswordBox, _viewModel.ConnectPassword); break;
        }
    }

    private void Sync(PasswordBox box, string value)
    {
        if (_syncing || box.Password == value) return;
        _syncing = true;
        try { box.Password = value; }
        finally { _syncing = false; }
    }

    private void PasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _viewModel is null) return;
        _syncing = true;
        try { _viewModel.Password = PasswordBox.Password; }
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
}
