using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas.Controls;

// The one row of buttons at the top of a page whose rows are checked, as Deploy's is: a box that checks every row, and
// Download, Import, Stage where the page has it, and Purge, each acting on the checked rows in turn, and at the right Storage, which opens
// the storage account the MCP tools keep their downloads in. Lexicons and Benchmarks both draw it.
public sealed class CheckedRowsBar : UserControl
{
    private readonly CheckBox _all = new() { MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _download = StandardButtons.Create("", "Download", "Download each checked row");
    private readonly Button _import = StandardButtons.Create("", "Import", "Import each checked row into Azure Data Explorer");
    private readonly Button _stage = StandardButtons.Create("", "Stage", "Make each checked set's questions ready to be asked, in Azure Data Explorer");
    private readonly Button _purge = StandardButtons.Create("", "Purge", "Remove each checked row from Azure Data Explorer and the folder");
    private readonly Button _storage = StandardButtons.Create("\uE8B7", "Storage", "Open the storage account in the Azure portal, to see the files the MCP tools downloaded");
    private Uri? _storageAddress;
    private IReadOnlyList<ICheckableRow> _rows = [];
    private bool _isWorking;

    public event EventHandler? DownloadClick;
    public event EventHandler? ImportClick;
    public event EventHandler? StageClick;
    public event EventHandler? PurgeClick;

    public CheckedRowsBar()
    {
        ToolTipService.SetToolTip(_all, "Check every row, or none");
        _all.Click += (_, _) =>
        {
            bool check = CheckedRows.AllState(_rows.Select(row => row.IsChecked).ToArray()) != true;
            foreach (var row in _rows)
                row.IsChecked = check;
            Update();
        };
        _download.Click += (_, _) => DownloadClick?.Invoke(this, EventArgs.Empty);
        _import.Click += (_, _) => ImportClick?.Invoke(this, EventArgs.Empty);
        _stage.Click += (_, _) => StageClick?.Invoke(this, EventArgs.Empty);
        _purge.Click += (_, _) => PurgeClick?.Invoke(this, EventArgs.Empty);
        _storage.Click += async (_, _) =>
        {
            if (_storageAddress is { } address)
                await Windows.System.Launcher.LaunchUriAsync(address);
        };
        _stage.Visibility = Visibility.Collapsed;
        _storage.Visibility = Visibility.Collapsed;
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _all, _download, _import, _stage, _purge } };
        var layout = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        Grid.SetColumn(_storage, 1);
        layout.Children.Add(steps);
        layout.Children.Add(_storage);
        Content = layout;
        Update();
    }

    // Where Storage goes; the button shows only once a deploy has named the account, and is pressable whatever is checked.
    public Uri? StorageAddress
    {
        get => _storageAddress;
        set
        {
            _storageAddress = value;
            _storage.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // The rows the bar acts on; set again whenever the page redraws them.
    public IReadOnlyList<ICheckableRow> Rows
    {
        get => _rows;
        set
        {
            foreach (var row in _rows)
                row.PropertyChanged -= RowChanged;
            _rows = value ?? [];
            foreach (var row in _rows)
                row.PropertyChanged += RowChanged;
            Update();
        }
    }

    public IReadOnlyList<ICheckableRow> Checked => _rows.Where(row => row.IsChecked).ToArray();

    // Only Benchmarks stages, since only a benchmark's questions are asked of Eve.
    public bool ShowsStage
    {
        get => _stage.Visibility == Visibility.Visible;
        set => _stage.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    // True while the bar's work runs, so a second press cannot start the same rows again.
    public bool IsWorking
    {
        get => _isWorking;
        set { _isWorking = value; Update(); }
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ICheckableRow.IsChecked))
            Update();
    }

    private void Update()
    {
        var checks = _rows.Select(row => row.IsChecked).ToArray();
        _all.IsChecked = CheckedRows.AllState(checks);
        int count = checks.Count(check => check);
        bool ready = count > 0 && !_isWorking;
        _download.IsEnabled = ready;
        _import.IsEnabled = ready;
        _stage.IsEnabled = ready;
        _purge.IsEnabled = ready;
        _all.IsEnabled = !_isWorking && checks.Length > 0;
    }
}
