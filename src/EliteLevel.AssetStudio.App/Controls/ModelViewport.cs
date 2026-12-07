using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.Rendering;

namespace EliteLevel.AssetStudio.App.Controls;

/// <summary>
/// Interactive 3D preview. Drag to orbit, right- or middle-drag to pan, wheel to zoom,
/// double-click to frame the model again. Pixels come from the CPU rasteriser, so the
/// preview looks the same on every platform and in headless tests.
/// </summary>
public sealed class ModelViewport : Control
{
    public static readonly StyledProperty<LoadedModel?> ModelProperty =
        AvaloniaProperty.Register<ModelViewport, LoadedModel?>(nameof(Model));

    public static readonly StyledProperty<IReadOnlyList<BonePose>?> PoseProperty =
        AvaloniaProperty.Register<ModelViewport, IReadOnlyList<BonePose>?>(nameof(Pose));

    public static readonly StyledProperty<bool> ShowTexturesProperty =
        AvaloniaProperty.Register<ModelViewport, bool>(nameof(ShowTextures), true);

    public static readonly StyledProperty<bool> ShowWireframeProperty =
        AvaloniaProperty.Register<ModelViewport, bool>(nameof(ShowWireframe));

    public static readonly StyledProperty<bool> ShowSkeletonProperty =
        AvaloniaProperty.Register<ModelViewport, bool>(nameof(ShowSkeleton));

    public static readonly StyledProperty<bool> ShowCollisionProperty =
        AvaloniaProperty.Register<ModelViewport, bool>(nameof(ShowCollision));

    public static readonly StyledProperty<int> ResetRequestProperty =
        AvaloniaProperty.Register<ModelViewport, int>(nameof(ResetRequest));

    private readonly OrbitCamera _camera = new();
    private WriteableBitmap? _bitmap;
    private bool _dirty = true;
    private bool _dragging;
    private Point _last;
    private PointerUpdateKind _button;

    static ModelViewport()
    {
        AffectsRender<ModelViewport>(PoseProperty, ShowTexturesProperty, ShowWireframeProperty, ShowSkeletonProperty, ShowCollisionProperty);
        FocusableProperty.OverrideDefaultValue<ModelViewport>(true);
    }

    public ModelViewport()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.SizeAll);
    }

    public LoadedModel? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public IReadOnlyList<BonePose>? Pose
    {
        get => GetValue(PoseProperty);
        set => SetValue(PoseProperty, value);
    }

    public bool ShowTextures
    {
        get => GetValue(ShowTexturesProperty);
        set => SetValue(ShowTexturesProperty, value);
    }

    public bool ShowWireframe
    {
        get => GetValue(ShowWireframeProperty);
        set => SetValue(ShowWireframeProperty, value);
    }

    public bool ShowSkeleton
    {
        get => GetValue(ShowSkeletonProperty);
        set => SetValue(ShowSkeletonProperty, value);
    }

    public bool ShowCollision
    {
        get => GetValue(ShowCollisionProperty);
        set => SetValue(ShowCollisionProperty, value);
    }

    /// <summary>Bump to frame the model again (the Reset view button).</summary>
    public int ResetRequest
    {
        get => GetValue(ResetRequestProperty);
        set => SetValue(ResetRequestProperty, value);
    }

    public OrbitCamera Camera => _camera;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ModelProperty || change.Property == ResetRequestProperty)
        {
            FrameModel();
        }

        if (change.Property == ModelProperty || change.Property == PoseProperty || change.Property == ShowTexturesProperty
            || change.Property == ShowWireframeProperty || change.Property == ShowSkeletonProperty || change.Property == ShowCollisionProperty
            || change.Property == ResetRequestProperty)
        {
            _dirty = true;
            InvalidateVisual();
        }
    }

    public void FrameModel()
    {
        var model = Model;
        _camera.Yaw = MathF.PI / 5f;
        _camera.Pitch = 0.25f;
        if (model is null)
        {
            return;
        }

        var bind = Posing.Pose(model.Model, null);
        var (min, max) = SoftwareRenderer.Bounds(model.Model, bind);
        _camera.Frame(min, max);
        _dirty = true;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (e.ClickCount == 2)
        {
            FrameModel();
            e.Handled = true;
            return;
        }

        _dragging = true;
        _last = point.Position;
        _button = point.Properties.PointerUpdateKind;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging)
        {
            return;
        }

        var position = e.GetPosition(this);
        var delta = position - _last;
        _last = position;
        var height = Math.Max(1.0, Bounds.Height);
        if (_button is PointerUpdateKind.RightButtonPressed or PointerUpdateKind.MiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _camera.Pan((float)(delta.X / height), (float)(delta.Y / height));
        }
        else
        {
            _camera.Orbit((float)(-delta.X * 0.01), (float)(delta.Y * 0.01));
        }

        _dirty = true;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
        _dirty = true;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _camera.Zoom(e.Delta.Y > 0 ? 0.88f : 1.0f / 0.88f);
        _dirty = true;
        InvalidateVisual();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width < 2 || bounds.Height < 2)
        {
            return;
        }

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        // Half resolution while dragging keeps big maps responsive.
        var quality = _dragging ? 0.5 : 1.0;
        var width = Math.Max(2, (int)(bounds.Width * scaling * quality));
        var height = Math.Max(2, (int)(bounds.Height * scaling * quality));
        if (_bitmap is null || _bitmap.PixelSize.Width != width || _bitmap.PixelSize.Height != height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
            _dirty = true;
        }

        if (_dirty)
        {
            Draw(width, height);
            _dirty = false;
        }

        context.DrawImage(_bitmap, new Rect(0, 0, width, height), new Rect(bounds.Size));
    }

    private void Draw(int width, int height)
    {
        var options = new RasterOptions
        {
            Textured = ShowTextures,
            Wireframe = ShowWireframe,
            Skeleton = ShowSkeleton,
            Collision = ShowCollision,
            BackgroundTop = 0x2E1A1A,
            BackgroundBottom = 0x0E0707,
            Accent = 0xD4AF37
        };
        byte[] pixels;
        var model = Model;
        if (model is null)
        {
            pixels = SoftwareRenderer.Render(new EliteLevel.AssetStudio.PluginApi.ModelAsset("empty", [], [], [], null, null, null),
                new PosedModel { Positions = [], Normals = [], BonePositions = [], BoneParents = [] }, _ => null, _camera, width, height, options);
        }
        else
        {
            var posed = Posing.Pose(model.Model, Pose);
            pixels = SoftwareRenderer.Render(model.Model, posed, model.Texture, _camera, width, height, options);
        }

        using var frame = _bitmap!.Lock();
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(pixels, y * width * 4, frame.Address + y * frame.RowBytes, width * 4);
        }
    }
}
