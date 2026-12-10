using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using NasCertificate.App.Services;
using NasCertificate.App.ViewModels;

namespace NasCertificate.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly StartupOptions _options;
    private readonly ShowcaseDirector _showcase;
    private bool _scrollQueued;

    public MainWindow(MainViewModel viewModel, StartupOptions options, ShowcaseDirector showcase)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _options = options;
        _showcase = showcase;
        DataContext = viewModel;

        // Never larger than the screen it opens on.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);

        SourceInitialized += (_, _) => WindowChrome.UseDarkTitleBar(this);
        Loaded += OnLoaded;

        viewModel.PropertyChanged += OnViewModelChanged;
        viewModel.LogEntries.CollectionChanged += OnLogChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;

        if (_options.Showcase is { } scene)
        {
            // Example data on screen; the wizard itself does not run.
            _showcase.Present(_viewModel, scene);
            return;
        }

        _viewModel.Start();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // A different step starts at its top, not wherever the last one was scrolled to.
            case nameof(MainViewModel.SelectedStep):
                StepScroll.ScrollToTop();
                break;

            case nameof(MainViewModel.IsLogOpen) when _viewModel.IsLogOpen:
                QueueScrollToLatest();
                break;
        }
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && _viewModel.IsLogOpen)
        {
            QueueScrollToLatest();
        }
    }

    /// <summary>Keeps the newest line in view; a burst of lines causes one scroll, not one each.</summary>
    private void QueueScrollToLatest()
    {
        if (_scrollQueued)
        {
            return;
        }

        _scrollQueued = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _scrollQueued = false;

            if (LogList.Items.Count > 0)
            {
                LogList.ScrollIntoView(LogList.Items[^1]);
            }
        });
    }
}
