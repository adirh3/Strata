using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace StrataTheme.Controls;

/// <summary>What an avatar's presence shows: nothing, an online dot, or a ring while it is busy.</summary>
public enum StrataAvatarPresence
{
    None,
    Online,
    Busy
}

/// <summary>
/// A round face: a picture (<see cref="Source"/>) or a glyph such as an emoji or initial on
/// <see cref="TemplatedControl.Background"/>, with an optional presence dot or ring. The glyph scales
/// with the avatar's size.
/// </summary>
/// <remarks>
/// <para><b>Template parts:</b> PART_Face, PART_Glyph, PART_Image, PART_Ring, PART_Dot.</para>
/// <para><b>Pseudo-classes:</b> :online, :busy, :image.</para>
/// </remarks>
public class StrataAvatar : TemplatedControl
{
    public static readonly StyledProperty<string?> GlyphProperty =
        AvaloniaProperty.Register<StrataAvatar, string?>(nameof(Glyph));

    public static readonly StyledProperty<IImage?> SourceProperty =
        AvaloniaProperty.Register<StrataAvatar, IImage?>(nameof(Source));

    public static readonly StyledProperty<StrataAvatarPresence> PresenceProperty =
        AvaloniaProperty.Register<StrataAvatar, StrataAvatarPresence>(nameof(Presence));

    /// <summary>Glyph size as a share of the avatar's height (emoji read best a little over half).</summary>
    public static readonly StyledProperty<double> GlyphScaleProperty =
        AvaloniaProperty.Register<StrataAvatar, double>(nameof(GlyphScale), 0.56);

    private TextBlock? _glyph;

    public string? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public IImage? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public StrataAvatarPresence Presence { get => GetValue(PresenceProperty); set => SetValue(PresenceProperty, value); }
    public double GlyphScale { get => GetValue(GlyphScaleProperty); set => SetValue(GlyphScaleProperty, value); }

    public StrataAvatar() => UpdatePseudoClasses();

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _glyph = e.NameScope.Find<TextBlock>("PART_Glyph");
        UpdateGlyphSize();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PresenceProperty || change.Property == SourceProperty)
            UpdatePseudoClasses();
        if (change.Property == BoundsProperty || change.Property == GlyphScaleProperty
            || change.Property == HeightProperty)
            UpdateGlyphSize();
    }

    private void UpdatePseudoClasses()
    {
        PseudoClasses.Set(":online", Presence == StrataAvatarPresence.Online);
        PseudoClasses.Set(":busy", Presence == StrataAvatarPresence.Busy);
        PseudoClasses.Set(":image", Source is not null);
    }

    private void UpdateGlyphSize()
    {
        if (_glyph is null)
            return;

        var height = double.IsNaN(Height) || Height <= 0 ? Bounds.Height : Height;
        if (height > 0)
            _glyph.FontSize = System.Math.Max(8, height * GlyphScale);
    }
}
