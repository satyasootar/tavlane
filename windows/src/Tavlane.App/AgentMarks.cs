using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tavlane.Core;

namespace Tavlane.App;

/// <summary>
/// The small mark that says who made or finished a work item: an AI provider, an agent the core's
/// table doesn't know, the command line, or you. Which provider a name belongs to is the core's
/// answer (<c>AppModel.ProviderOf</c>); this only draws it.
/// A provider's mark is its own logo where the file could be taken from the provider's site
/// (<see cref="Logo"/>: the shapes as that file has them, only scaled), and a letter tile in the
/// app's own style for the others. The logos are trademarks of their owners, shown only to name the
/// agent that did the work; the README lists them. A logo is never drawn from memory: a provider
/// gets one when its file is at hand, with where and when it was taken written beside it.
/// </summary>
public static class AgentMarks
{
    // Cursor's cube: the first path of https://ptht05hbb1ssoooe.public.blob.vercel-storage.com/assets/brand/brand-logo-1.svg,
    // which https://cursor.com/brand offers (taken 2026-12-23). That file is the cube and the
    // wordmark, 1600 by 1000, #EDECEC on #1B1913; the cube sits in x 400 to 566.79, y 395 to 585.
    private const string CursorCube = "M563.463 439.971L487.344 396.057C484.899 394.646 481.883 394.646 479.439 396.057L403.323 439.971C401.269 441.156 400 443.349 400 445.723V534.276C400 536.647 401.269 538.843 403.323 540.029L479.443 583.943C481.887 585.353 484.903 585.353 487.347 583.943L563.466 540.029C565.521 538.843 566.79 536.651 566.79 534.276V445.723C566.79 443.352 565.521 441.156 563.466 439.971H563.463ZM558.681 449.273L485.199 576.451C484.703 577.308 483.391 576.958 483.391 575.966V492.691C483.391 491.027 482.501 489.488 481.058 488.652L408.887 447.016C408.03 446.52 408.38 445.209 409.373 445.209H556.337C558.424 445.209 559.728 447.47 558.685 449.276H558.681V449.273Z";

    // Claude's spark, OpenAI's blossom, and Gemini's star: the one path each of claude.svg, openai.svg,
    // and googlegemini.svg in the Simple Icons set (https://simpleicons.org, taken 2026-12-28), 24 by 24
    // files. The numbers are the files', only written apart.
    private const string ClaudeSpark = "m 4.7144 15.9555 4.7174 -2.6471 .079 -.2307 -.079 -.1275 h -.2307 l -.7893 -.0486 -2.6956 -.0729 -2.3375 -.0971 -2.2646 -.1214 -.5707 -.1215 -.5343 -.7042 .0546 -.3522 .4797 -.3218 .686 .0608 1.5179 .1032 2.2767 .1578 1.6514 .0972 2.4468 .255 h .3886 l .0546 -.1579 -.1336 -.0971 -.1032 -.0972 L 6.973 9.8356 l -2.55 -1.6879 -1.3356 -.9714 -.7225 -.4918 -.3643 -.4614 -.1578 -1.0078 .6557 -.7225 .8803 .0607 .2246 .0607 .8925 .686 1.9064 1.4754 2.4893 1.8336 .3643 .3035 .1457 -.1032 .0182 -.0728 -.164 -.2733 -1.3539 -2.4467 -1.445 -2.4893 -.6435 -1.032 -.17 -.6194 c -.0607 -.255 -.1032 -.4674 -.1032 -.7285 L 6.287 .1335 6.6997 0 l .9957 .1336 .419 .3642 .6192 1.4147 1.0018 2.2282 1.5543 3.0296 .4553 .8985 .2429 .8318 .091 .255 h .1579 v -.1457 l .1275 -1.706 .2368 -2.0947 .2307 -2.6957 .0789 -.7589 .3764 -.9107 .7468 -.4918 .5828 .2793 .4797 .686 -.0668 .4433 -.2853 1.8517 -.5586 2.9021 -.3643 1.9429 h .2125 l .2429 -.2429 .9835 -1.3053 1.6514 -2.0643 .7286 -.8196 .85 -.9046 .5464 -.4311 h 1.0321 l .759 1.1293 -.34 1.1657 -1.0625 1.3478 -.8804 1.1414 -1.2628 1.7 -.7893 1.36 .0729 .1093 .1882 -.0183 2.8535 -.607 1.5421 -.2794 1.8396 -.3157 .8318 .3886 .091 .3946 -.3278 .8075 -1.967 .4857 -2.3072 .4614 -3.4364 .8136 -.0425 .0304 .0486 .0607 1.5482 .1457 .6618 .0364 h 1.621 l 3.0175 .2247 .7892 .522 .4736 .6376 -.079 .4857 -1.2142 .6193 -1.6393 -.3886 -3.825 -.9107 -1.3113 -.3279 h -.1822 v .1093 l 1.0929 1.0686 2.0035 1.8092 2.5075 2.3314 .1275 .5768 -.3218 .4554 -.34 -.0486 -2.2039 -1.6575 -.85 -.7468 -1.9246 -1.621 h -.1275 v .17 l .4432 .6496 2.3436 3.5214 .1214 1.0807 -.17 .3521 -.6071 .2125 -.6679 -.1214 -1.3721 -1.9246 L 14.38 17.959 l -1.1414 -1.9428 -.1397 .079 -.674 7.2552 -.3156 .3703 -.7286 .2793 -.6071 -.4614 -.3218 -.7468 .3218 -1.4753 .3886 -1.9246 .3157 -1.53 .2853 -1.9004 .17 -.6314 -.0121 -.0425 -.1397 .0182 -1.4328 1.9672 -2.1796 2.9446 -1.7243 1.8456 -.4128 .164 -.7164 -.3704 .0667 -.6618 .4008 -.5889 2.386 -3.0357 1.4389 -1.882 .929 -1.0868 -.0062 -.1579 h -.0546 l -6.3385 4.1164 -1.1293 .1457 -.4857 -.4554 .0608 -.7467 .2307 -.2429 1.9064 -1.3114 Z";
    private const string OpenAiBlossom = "M 22.2819 9.8211 a 5.9847 5.9847 0 0 0 -.5157 -4.9108 6.0462 6.0462 0 0 0 -6.5098 -2.9 A 6.0651 6.0651 0 0 0 4.9807 4.1818 a 5.9847 5.9847 0 0 0 -3.9977 2.9 6.0462 6.0462 0 0 0 .7427 7.0966 5.98 5.98 0 0 0 .511 4.9107 6.051 6.051 0 0 0 6.5146 2.9001 A 5.9847 5.9847 0 0 0 13.2599 24 a 6.0557 6.0557 0 0 0 5.7718 -4.2058 5.9894 5.9894 0 0 0 3.9977 -2.9001 6.0557 6.0557 0 0 0 -.7475 -7.0729 z m -9.022 12.6081 a 4.4755 4.4755 0 0 1 -2.8764 -1.0408 l .1419 -.0804 4.7783 -2.7582 a .7948 .7948 0 0 0 .3927 -.6813 v -6.7369 l 2.02 1.1686 a .071 .071 0 0 1 .038 .052 v 5.5826 a 4.504 4.504 0 0 1 -4.4945 4.4944 z m -9.6607 -4.1254 a 4.4708 4.4708 0 0 1 -.5346 -3.0137 l .142 .0852 4.783 2.7582 a .7712 .7712 0 0 0 .7806 0 l 5.8428 -3.3685 v 2.3324 a .0804 .0804 0 0 1 -.0332 .0615 L 9.74 19.9502 a 4.4992 4.4992 0 0 1 -6.1408 -1.6464 z M 2.3408 7.8956 a 4.485 4.485 0 0 1 2.3655 -1.9728 V 11.6 a .7664 .7664 0 0 0 .3879 .6765 l 5.8144 3.3543 -2.0201 1.1685 a .0757 .0757 0 0 1 -.071 0 l -4.8303 -2.7865 A 4.504 4.504 0 0 1 2.3408 7.872 z m 16.5963 3.8558 L 13.1038 8.364 15.1192 7.2 a .0757 .0757 0 0 1 .071 0 l 4.8303 2.7913 a 4.4944 4.4944 0 0 1 -.6765 8.1042 v -5.6772 a .79 .79 0 0 0 -.407 -.667 z m 2.0107 -3.0231 l -.142 -.0852 -4.7735 -2.7818 a .7759 .7759 0 0 0 -.7854 0 L 9.409 9.2297 V 6.8974 a .0662 .0662 0 0 1 .0284 -.0615 l 4.8303 -2.7866 a 4.4992 4.4992 0 0 1 6.6802 4.66 z M 8.3065 12.863 l -2.02 -1.1638 a .0804 .0804 0 0 1 -.038 -.0567 V 6.0742 a 4.4992 4.4992 0 0 1 7.3757 -3.4537 l -.142 .0805 L 8.704 5.459 a .7948 .7948 0 0 0 -.3927 .6813 z m 1.0976 -2.3654 l 2.602 -1.4998 2.6069 1.4998 v 2.9994 l -2.5974 1.4997 -2.6067 -1.4997 Z";
    private const string GeminiStar = "M 11.04 19.32 Q 12 21.51 12 24 q 0 -2.49 .93 -4.68 .96 -2.19 2.58 -3.81 t 3.81 -2.55 Q 21.51 12 24 12 q -2.49 0 -4.68 -.93 a 12.3 12.3 0 0 1 -3.81 -2.58 12.3 12.3 0 0 1 -2.58 -3.81 Q 12 2.49 12 0 q 0 2.49 -.96 4.68 -.93 2.19 -2.55 3.81 a 12.3 12.3 0 0 1 -3.81 2.58 Q 2.49 12 0 12 q 2.49 0 4.68 .96 2.19 .93 3.81 2.55 t 2.55 3.81";

    // Antigravity's icon in one color: the path of https://antigravity.google/assets/brand/logos/antigravity-symbol-one-color.svg,
    // which https://antigravity.google/press offers in black and in white (taken 2026-12-31), 207 by 207.
    private const string AntigravityIcon = "M175.277 181.636C185.19 189.071 200.06 184.115 186.429 170.484C145.536 130.83 154.211 21.7824 103.404 21.7824C52.598 21.7824 61.2722 130.83 20.3793 170.484C5.50921 185.354 21.6185 189.071 31.532 181.636C69.9465 155.614 67.4681 109.764 103.404 109.764C139.34 109.764 136.862 155.614 175.277 181.636Z";

    // OpenCode's logo: the two paths of opencode-logo-light-square.svg and opencode-logo-dark-square.svg from
    // https://opencode.ai/brand (taken 2026-12-31), 240 by 300. The page says to keep its two tones and its shape.
    private const string OpenCodeFrame = "M180 60H60V240H180V60ZM240 300H0V0H240V300Z";
    private const string OpenCodeInside = "M180 240H60V120H180V240Z";

    // Kiro has a letter tile: https://aws.amazon.com/trademark-guidelines/ asks for a licence to use its logo.

    // Mistral AI's mark: the ten rectangles of https://mistral.ai/favicon.svg (taken 2026-12-23), a
    // 183 by 183 file: x, y, width, height, fill. https://mistral.ai/brand offers the same mark as
    // PNG only, and says not to deform or recolor it and to use one color on a busy background.
    private static readonly (double X, double Y, double W, double H, string Fill)[] MistralBlocks =
    [
        (33, 33, 24, 23, "#FFAF01"), (33, 56, 47, 24, "#FF8204"), (33, 80, 118, 23, "#FA500F"),
        (127, 103, 24, 24, "#E10500"), (80, 103, 24, 24, "#E10500"), (33, 103, 24, 24, "#E10500"),
        (104, 127, 70, 23, "#C4001D"), (10, 127, 70, 23, "#C4001D"), (104, 56, 47, 24, "#FF8204"),
        (127, 33, 24, 23, "#FFAF01"),
    ];

    /// <summary>
    /// A provider's own logo at <paramref name="size"/>, or null for one that has only a letter tile.
    /// The shapes keep the file's coordinates and are moved and scaled as one, never reshaped.
    /// <paramref name="ink"/> draws it in one color, for dense rows; without it the logo has the
    /// file's colors (Cursor's has none of its own: it takes the text color).
    /// </summary>
    private static FrameworkElement? Logo(string providerId, double size, Brush? ink)
    {
        // The square of the file that holds the mark: its left, top, and side.
        var (left, top, side) = providerId switch
        {
            "cursor" => (388.395, 395.0, 190.0), "mistral" => (10.0, 9.5, 164.0), "claude" or "openai" or "gemini" => (0.0, 0.0, 24.0),
            "antigravity" => (0.0, 0.0, 207.0), "opencode" => (-30.0, 0.0, 300.0), _ => (0, 0, 0),
        };
        if (side == 0) return null;
        var canvas = new Canvas { Width = side, Height = side };
        void Add(Shape shape, double x, double y)
        {
            Canvas.SetLeft(shape, x - left);
            Canvas.SetTop(shape, y - top);
            canvas.Children.Add(shape);
        }
        // One path, in its own color; Cursor's and OpenAI's have none and take the text color.
        var (path, fill) = providerId switch
        {
            "cursor" => (CursorCube, null), "claude" => (ClaudeSpark, "#D97757"), "openai" => (OpenAiBlossom, null), "gemini" => (GeminiStar, "#4796E3"),
            "antigravity" => (AntigravityIcon, null),
            _ => (null, (string?)null),
        };
        if (providerId == "opencode")
        {
            var dark = Ui.IsDark;
            foreach (var (part, tone) in new[] { (OpenCodeInside, dark ? "#4B4B4B" : "#D2D2D2"), (OpenCodeFrame, dark ? "#EEEEEE" : "#1F1F1F") })
                Add(new Microsoft.UI.Xaml.Shapes.Path { Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), part), Fill = Ui.HexBrush(tone) }, 0, 0);
        }
        else if (path is not null)
        {
            Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), path),
                Fill = ink ?? (fill is null ? Ui.TextPrimary : Ui.HexBrush(fill)),
            }, 0, 0);
        }
        else
        {
            foreach (var block in MistralBlocks)
                Add(new Rectangle { Width = block.W, Height = block.H, Fill = ink ?? Ui.HexBrush(block.Fill) }, block.X, block.Y);
        }
        return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>A provider's letters and tile color (a palette token or a hex color).</summary>
    private static (string Letters, string Color) Look(string providerId) => providerId switch
    {
        "claude" => ("C", "orange"),
        "openai" => ("O", "green"),
        "gemini" => ("G", "blue"),
        "deepseek" => ("D", "indigo"),
        "grok" => ("X", "#737373"),
        "mistral" => ("M", "red"),
        "qwen" => ("Q", "purple"),
        "copilot" => ("Co", "#6E7781"),
        "cursor" => ("Cu", "teal"),
        "kiro" => ("K", "purple"),
        _ => ("?", "#737373"),
    };

    /// <summary>
    /// The mark for an actor name from History: the provider's logo or its letter tile.
    /// <paramref name="quiet"/> draws it in the text color with no fill, for dense rows, so a board
    /// of cards doesn't turn into a rainbow.
    /// </summary>
    public static FrameworkElement Mark(AppModel model, string actor, double size = 16, bool quiet = false)
    {
        var provider = model.ProviderOf(actor);
        if (provider.Id is "you" or "cli")
        {
            // A person for the app, a prompt for the command line.
            return Ui.Icon(provider.Id == "you" ? "\uE77B" : "\uE756", size * 0.9, Ui.TextSecondary);
        }
        if (Logo(provider.Id, size, quiet ? Ui.TextSecondary : null) is { } logo) return logo;
        var known = provider.Id != "agent";
        var (letters, colorName) = known ? Look(provider.Id) : (actor.Trim()[..1].ToUpperInvariant(), "#737373");
        var color = Ui.Token(colorName);
        return new Border
        {
            Width = size,
            Height = size,
            // A rounded square for a provider, a circle for an agent only known by its name.
            CornerRadius = new CornerRadius(known ? size * 0.28 : size / 2),
            Background = quiet ? null : Ui.Solid(color),
            BorderBrush = quiet ? Ui.TextTertiary : null,
            BorderThickness = new Thickness(quiet ? 1 : 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = letters,
                FontSize = Math.Round(size * (letters.Length > 1 ? 0.46 : 0.6)),
                FontWeight = FontWeights.SemiBold,
                Foreground = quiet ? Ui.TextSecondary : Ui.Solid(Ui.ContrastInk(color)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextLineBounds = TextLineBounds.Tight,
            },
        };
    }

    /// <summary>
    /// For a Kanban card or a List row: the maker's mark, and on a done item the finisher's with a
    /// check. Nothing when the Display switch "Agents" is off.
    /// </summary>
    public static FrameworkElement? OnCard(AppModel model, TaskItem task)
    {
        if (!model.Settings.Bool(SettingKey.ShowAgents)) return null;
        var says = $"Created by {model.ActorTitle(task.CreatedBy)}";
        var row = Ui.Row(3, Mark(model, task.CreatedBy, 13, quiet: true));
        if (task.Status == TaskStatus.Done)
        {
            says += $", finished by {model.ActorTitle(task.CompletedBy)}";
            row.Children.Add(Ui.Row(1, Mark(model, task.CompletedBy, 13, quiet: true), Ui.Icon("\uE73E", 8, Ui.TextTertiary)));
        }
        return row.Tip(says).Id($"agents-{model.Identifier(task)}", says);
    }

    /// <summary>The mark with the name beside it: "Claude · claude-code".</summary>
    public static StackPanel Named(AppModel model, string actor, double size = 16, string? id = null)
    {
        var name = Ui.Text(model.ActorTitle(actor), 13, null, Ui.TextSecondary);
        if (id is not null) name.Id(id);
        return Ui.Row(6, Mark(model, actor, size), name);
    }
}
