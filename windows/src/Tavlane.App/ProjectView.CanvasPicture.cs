using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Tavlane.Core;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Tavlane.App;

// A design page saved as a picture (OB-62).
public sealed partial class ProjectView
{
    /// The whole page as a PNG in the user's Pictures, in the colors it is shown in. It is drawn once
    /// more, at full size and with every word, on a sheet under the page: what is on screen is a part.
    private async Task CanvasSavePicture()
    {
        if (canvasRoot is null || canvasBoard is not { } board || CanvasPlan.Bounds(board.Nodes) is not { } all) return;
        // Room for the names over frames, and some ground around.
        var box = new CanvasBox(all.X - 40, all.Y - 56, all.Width + 80, all.Height + 96);
        var sheet = new Canvas { Width = box.Width, Height = box.Height, Background = Ui.Sunk, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(sheet, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var world = new Canvas { RenderTransform = new TranslateTransform { X = -box.X, Y = -box.Y } };
        sheet.Children.Add(world);
        var pictures = new List<Task>();
        var (detail, realized) = (canvasDetail, canvasRealized);
        (canvasDetail, canvasRealized) = (CanvasDetail.Full, box);
        try
        {
            var arrows = new Canvas();
            Canvas.SetZIndex(arrows, 100);
            world.Children.Add(arrows);
            CanvasDrawEdges(arrows, _ => true);
            foreach (var node in board.Nodes)
            {
                var drawn = CanvasDrawNode(node);
                Canvas.SetZIndex(drawn.Element, node.Kind == "group" ? CanvasPlan.Depth(node, canvasById) : 200);
                Canvas.SetLeft(drawn.Element, node.X);
                Canvas.SetTop(drawn.Element, node.Y);
                world.Children.Add(drawn.Element);
                if (drawn.Name is { } name)
                {
                    drawn.Choose?.Invoke(false);
                    name.Width = Math.Max(node.Width, 72);
                    Canvas.SetZIndex(name, 250);
                    Canvas.SetLeft(name, node.X);
                    Canvas.SetTop(name, node.Y - CanvasNameHeight);
                    world.Children.Add(name);
                }
                if (drawn.Picture is { } picture && (CanvasPictureFile(node, true) ?? CanvasPictureFile(node, false)) is { } from)
                    pictures.Add(PrototypePictures.Load(picture, from, PrototypeSite.PictureStep(node.Width * 2)));
            }
        }
        finally
        {
            (canvasDetail, canvasRealized) = (detail, realized);
        }
        canvasRoot.Children.Insert(0, sheet);
        try
        {
            await Task.WhenAll(pictures);
            sheet.UpdateLayout();
            // Pictures and text are drawn a frame after they are laid out.
            await Task.Delay(100);
            // Twice its size to stay sharp, less for a page so large that the picture would not open anywhere.
            var pixels = Math.Min(2, 8000 / Math.Max(box.Width, box.Height));
            var shot = new RenderTargetBitmap();
            await shot.RenderAsync(sheet, (int)(box.Width * pixels), (int)(box.Height * pixels));
            var bytes = (await shot.GetPixelsAsync()).ToArray();
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)shot.PixelWidth, (uint)shot.PixelHeight, 96, 96, bytes);
            await encoder.FlushAsync();
            var png = new byte[output.Size];
            output.Seek(0);
            await output.AsStreamForRead().ReadExactlyAsync(png);
            var folder = shell.Launch.IsTest ? Path.GetDirectoryName(shell.Launch.StorePath)! : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            var file = CanvasPlan.FreeFile(folder, board.Name, ".png", File.Exists);
            await File.WriteAllBytesAsync(file, png);
            Model.Toasts.Show(new Toast { Id = "canvas-picture", Title = $"Saved {Path.GetFileName(file)} to Pictures" });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            shell.ShowError($"The picture could not be saved. {error.Message}");
        }
        finally
        {
            canvasRoot.Children.Remove(sheet);
        }
    }
}
