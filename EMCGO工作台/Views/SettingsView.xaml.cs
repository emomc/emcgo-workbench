using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Emcgo.ViewModels;

namespace Emcgo.Views;

public partial class SettingsView : UserControl
{
    private SettingsViewModel? observedSettings;
    private bool synchronizingKey;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => AttachSettings();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (observedSettings is not null)
        {
            observedSettings.PropertyChanged -= OnSettingsPropertyChanged;
            observedSettings = null;
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded)
        {
            AttachSettings();
        }
    }

    private void AttachSettings()
    {
        if (observedSettings is not null)
        {
            observedSettings.PropertyChanged -= OnSettingsPropertyChanged;
        }

        observedSettings = (DataContext as MainViewModel)?.Settings;
        if (observedSettings is not null)
        {
            observedSettings.PropertyChanged += OnSettingsPropertyChanged;
            SynchronizePassword();
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.ApiKey))
        {
            SynchronizePassword();
        }
    }

    private void SynchronizePassword()
    {
        if (observedSettings is null || ApiKeyBox.Password == observedSettings.ApiKey)
        {
            return;
        }

        synchronizingKey = true;
        try
        {
            ApiKeyBox.Password = observedSettings.ApiKey;
        }
        finally
        {
            synchronizingKey = false;
        }
    }

    private void ApiKeyBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!synchronizingKey && IsLoaded && DataContext is MainViewModel viewModel &&
            viewModel.Settings.ApiKey != ApiKeyBox.Password)
        {
            viewModel.Settings.ApiKey = ApiKeyBox.Password;
        }
    }
}
