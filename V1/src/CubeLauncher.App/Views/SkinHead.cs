using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace CubeLauncher.App.Views;

/// <summary>
/// 把皮肤图里的“脸”（8×8）和“帽子层”（8×8）叠起来显示，放大时用最近邻，保持像素风。
/// 不做像素拷贝：两张 Image 各自裁出皮肤的一小块。
/// </summary>
public sealed class SkinHead : Panel
{
    public static readonly StyledProperty<Bitmap?> SkinProperty =
        AvaloniaProperty.Register<SkinHead, Bitmap?>(nameof(Skin));

    private readonly Image _face = NewLayer();
    private readonly Image _hat = NewLayer();

    static SkinHead()
    {
        SkinProperty.Changed.AddClassHandler<SkinHead>((head, _) => head.Rebuild());
    }

    public SkinHead()
    {
        Children.Add(_face);
        Children.Add(_hat);
    }

    public Bitmap? Skin
    {
        get => GetValue(SkinProperty);
        set => SetValue(SkinProperty, value);
    }

    private static Image NewLayer()
    {
        var image = new Image { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
        return image;
    }

    private void Rebuild()
    {
        var skin = Skin;
        // 只认 64 宽、至少 32 高的标准皮肤；别的尺寸不画，免得裁出一团乱码
        if (skin is null || skin.PixelSize.Width != 64 || skin.PixelSize.Height < 32)
        {
            _face.Source = null;
            _hat.Source = null;
            return;
        }
        _face.Source = new CroppedBitmap(skin, new PixelRect(8, 8, 8, 8));
        _hat.Source = SkinModel.HatVisible(skin) ? new CroppedBitmap(skin, new PixelRect(40, 8, 8, 8)) : null;
    }
}

/// <summary>从皮肤图的像素判断是不是“纤细（Alex）”手臂，用来给导入对话框一个默认选项。</summary>
public static class SkinModel
{
    /// <summary>
    /// 帽子层要不要画。64×64 的新皮肤按透明度正常画；
    /// 64×32 的老皮肤遵循游戏自己的兼容规则：右半部分（x≥32）里一个半透明像素都没有（alpha 全 ≥128）时，
    /// 整块都当透明处理。否则老皮肤那块不透明的黑底会盖住脸。读取失败时按“不画”处理，宁可少一层也不盖脸。
    /// </summary>
    public static bool HatVisible(Bitmap skin)
    {
        try
        {
            if (skin.PixelSize.Height >= 64) return true;
            const int w = 32, h = 32, stride = w * 4;
            var buffer = new byte[stride * h];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(buffer, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                skin.CopyPixels(new PixelRect(32, 0, w, h), handle.AddrOfPinnedObject(), buffer.Length, stride);
            }
            finally
            {
                handle.Free();
            }
            for (var i = 3; i < buffer.Length; i += 4)
                if (buffer[i] < 128) return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 新版皮肤（64×64）右臂背面：经典款占 x=52..55，纤细款只到 x=53，
    /// 所以纤细款在 x=54、55 这两列（y=20..31）是完全透明的。64×32 的老皮肤一定是经典款。
    /// 读取失败时返回 false（按经典款），用户仍可在对话框里手动改。
    /// </summary>
    public static bool LooksSlim(Bitmap skin)
    {
        try
        {
            if (skin.PixelSize.Width != 64 || skin.PixelSize.Height != 64) return false;
            const int stride = 2 * 4;
            var buffer = new byte[stride * 12];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(buffer, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                skin.CopyPixels(new PixelRect(54, 20, 2, 12), handle.AddrOfPinnedObject(), buffer.Length, stride);
            }
            finally
            {
                handle.Free();
            }
            for (var i = 3; i < buffer.Length; i += 4)
                if (buffer[i] != 0) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
