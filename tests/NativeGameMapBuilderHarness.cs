using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using LSPDFRMobileCommandBridge;

internal static class NativeGameMapBuilderHarness
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "LSPDFRNativeMap-" + Guid.NewGuid().ToString("N"));
        try
        {
            string[] paths = new string[6];
            Color[] colors = { Color.Red, Color.Green, Color.Blue, Color.Yellow, Color.Magenta, Color.Cyan };
            for (int i = 0; i < paths.Length; i++)
            {
                paths[i] = Path.Combine(root, "source-" + i + ".png");
                Directory.CreateDirectory(root);
                using (Bitmap source = new Bitmap(128, 128))
                using (Graphics graphics = Graphics.FromImage(source))
                { graphics.Clear(colors[i]); source.Save(paths[i], System.Drawing.Imaging.ImageFormat.Png); }
            }

            Dictionary<string, object> metadata = NativeGameMapBuilder.GenerateTilePyramid(paths, Path.Combine(root, "data"), DateTime.UtcNow);
            Require(Convert.ToInt32(metadata["width"]) == 256 && Convert.ToInt32(metadata["height"]) == 384, "Map dimensions were not assembled from the 2×3 source texture layout.");
            Require(Convert.ToInt32(metadata["maxZoom"]) == 0 && (string)metadata["tileExtension"] == "jpg", "Map zoom or served image format metadata is incorrect.");
            string tileDirectory = Path.Combine(root, "data", "map-tiles", "game", "0");
            Require(File.Exists(Path.Combine(tileDirectory, "0-0.jpg")) && File.Exists(Path.Combine(tileDirectory, "0-1.jpg")), "Expected Leaflet tile files were not generated.");
            using (Bitmap top = new Bitmap(Path.Combine(tileDirectory, "0-0.jpg")))
            using (Bitmap bottom = new Bitmap(Path.Combine(tileDirectory, "0-1.jpg")))
            {
                Require(top.Width == 256 && top.Height == 256 && bottom.Width == 256 && bottom.Height == 256, "Map tiles are not the required 256×256 size.");
                Require(top.GetPixel(10, 10).R > 180 && top.GetPixel(10, 10).G < 100, "Top-left minimap source tile was placed incorrectly.");
                Require(bottom.GetPixel(10, 10).R > 150 && bottom.GetPixel(10, 10).B > 150 && bottom.GetPixel(10, 10).G < 100, "Bottom-left minimap source tile was placed incorrectly.");
            }
            string mapFile = Path.Combine(root, "data", "map", "map.json");
            Require(File.Exists(mapFile), "Map metadata was not published after the tile set.");
            Console.WriteLine("Native GTA map tile generation: PASS; 2×3 source texture order, JPEG tiles, metadata.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Native GTA map tile generation: FAIL - " + exception);
            return 1;
        }
        finally
        {
            string temp = Path.GetFullPath(Path.GetTempPath());
            string target = Path.GetFullPath(root);
            if (target.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target)) Directory.Delete(target, true);
        }
    }
}
