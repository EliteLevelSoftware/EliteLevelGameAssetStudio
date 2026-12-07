using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using EliteLevel.AssetStudio.App.ViewModels;

namespace EliteLevel.AssetStudio.App;

public partial class MainWindow : EliteLevel.Avalonia.Controls.EliteWindow
{
    public MainWindow()
    {
        InitializeComponent();
        DragDrop.AddDropHandler(this, OnDrop);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        Opened += (_, _) =>
        {
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName is nameof(MainViewModel.Page))
                    {
                        MoveMarker();
                    }
                };
            }

            MoveMarker();
            UpdateFrame();
            Model?.UpdateCredit(Bounds.Width);
            var startup = Program.StartupArgs.FirstOrDefault(arg => !arg.StartsWith('-'));
            if (!string.IsNullOrEmpty(startup) && DataContext is MainViewModel model)
            {
                _ = model.OpenAsync(startup);
            }
        };
        SizeChanged += (_, _) => Model?.UpdateCredit(Bounds.Width);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == WindowStateProperty || change.Property == ActualTransparencyLevelProperty)
            {
                UpdateFrame();
            }
        };
    }

    private MainViewModel? Model => DataContext as MainViewModel;

    private void UpdateFrame()
    {
        var flat = WindowState is WindowState.Maximized or WindowState.FullScreen
            || ActualTransparencyLevel == WindowTransparencyLevel.None;
        if (this.TryFindResource("ElShadowWindow", out var resource) && resource is BoxShadows shadow)
        {
            Shell.BoxShadow = flat ? default : shadow;
        }
    }

    private void OnDrag(object? sender, PointerPressedEventArgs e) => DragMove(e);

    private void OnMinimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private async void OnOpenFile(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a disc image, archive, or game folder",
            AllowMultiple = false
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (!string.IsNullOrEmpty(path) && Model is not null)
        {
            await Model.OpenAsync(path);
        }
    }

    private async void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open a PC or console game folder",
            AllowMultiple = false
        });
        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (!string.IsNullOrEmpty(path) && Model is not null)
        {
            await Model.OpenAsync(path);
        }
    }

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Export raw assets",
            AllowMultiple = false
        });
        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (!string.IsNullOrEmpty(path) && Model is not null)
        {
            await Model.ExportAsync(path);
        }
    }

    private async void OnExportGltf(object? sender, RoutedEventArgs e)
    {
        if (Model?.ViewerModel is not { } loaded)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export glTF",
            SuggestedFileName = string.Concat(loaded.Model.Name.Split(Path.GetInvalidFileNameChars())) + ".glb",
            DefaultExtension = "glb",
            FileTypeChoices = [new FilePickerFileType("Binary glTF") { Patterns = ["*.glb"] }]
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            await Model.ExportGltfAsync(path);
        }
    }

    private async void OnCopyDetail(object? sender, RoutedEventArgs e)
    {
        if (Model is not null && Clipboard is not null)
        {
            await Clipboard.SetTextAsync(Model.ErrorDetail);
        }
    }

    private void OnEnable(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PluginRow row })
        {
            Model?.EnablePluginCommand.Execute(row.Id);
        }
    }

    private void OnTreeSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is AssetNode { Entry: not null } node && Model is not null)
        {
            var row = Model.Rows.FirstOrDefault(item => item.Entry.Id == node.Entry.Id);
            if (row is not null)
            {
                Model.SelectedRow = row;
            }
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Model?.ShowAbout == true)
        {
            Model.CloseAboutCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.O)
        {
            OnOpenFile(sender, e);
            e.Handled = true;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.K)
        {
            SearchBox.Focus();
            e.Handled = true;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.E)
        {
            OnExport(sender, e);
            e.Handled = true;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

#pragma warning disable CS0618
    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (!e.Data.Contains(DataFormats.Files) || Model is null)
        {
            return;
        }

        var path = e.Data.GetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            await Model.OpenAsync(path);
        }
    }
#pragma warning restore CS0618

    private void MoveMarker()
    {
        Control target = Model?.Page switch
        {
            "containers" => NavContainers,
            "raw" => NavRaw,
            "tables" => NavTables,
            "models" => NavModels,
            "textures" => NavTextures,
            "animations" => NavAnimations,
            "settings" => NavSettings,
            "help" => NavHelp,
            _ => NavAll
        };
        var point = VisualExtensions.TranslatePoint(target, new Point(0, Math.Max(0, (target.Bounds.Height - 24) / 2)), NavColumn);
        if (point is not null && Marker.RenderTransform is TranslateTransform shift)
        {
            shift.Y = point.Value.Y;
        }
    }
}
