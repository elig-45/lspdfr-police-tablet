using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace LSPDFRMobileCommandBridge
{
    // Builds local Leaflet tiles from the six installed minimap_sea textures.
    // It only reads GTA archives and runs below-normal on a worker thread.
    internal sealed class NativeGameMapBuilder : IDisposable
    {
        private const int TileSize = 256;
        private static readonly Dictionary<string, object> Bounds = new Dictionary<string, object>
        {
            { "minX", -4140 }, { "maxX", 4860 }, { "minY", -5100 }, { "maxY", 8400 }
        };

        private readonly string gameRoot;
        private readonly string dataRoot;
        private readonly string rageCliPath;
        private readonly string keyCache;
        private readonly Action<string> log;
        private readonly Action changed;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024 };
        private readonly NativeRageCli rageCli;
        private Thread worker;
        private volatile bool stopping;

        internal NativeGameMapBuilder(string gamePath, string localDataRoot, string contentRoot, Action<string> logger, Action onChanged)
        {
            gameRoot = Path.GetFullPath(gamePath);
            dataRoot = Path.GetFullPath(localDataRoot);
            rageCliPath = Path.Combine(contentRoot, "tools", "rage.exe");
            keyCache = Path.Combine(Path.GetDirectoryName(dataRoot), "rage-cli-key-cache");
            rageCli = new NativeRageCli(rageCliPath, gameRoot, keyCache);
            log = logger;
            changed = onChanged;
        }

        internal void Start()
        {
            if (IsMapAvailable()) return;
            worker = new Thread(BuildIfNeeded) { IsBackground = true, Name = "LSPDFR Tablet native map builder", Priority = ThreadPriority.BelowNormal };
            worker.Start();
        }

        private bool IsMapAvailable()
        {
            Dictionary<string, object> metadata = ReadJson(Path.Combine(dataRoot, "map", "map.json"));
            if (String.IsNullOrEmpty(Convert.ToString(Value(metadata, "source"), CultureInfo.InvariantCulture))) return false;
            string tileRoot = Path.Combine(dataRoot, "map-tiles");
            foreach (string style in StringList(Value(metadata, "styles")))
                if (Regex.IsMatch(style, "^[a-zA-Z0-9_-]{1,64}$") && Directory.Exists(Path.Combine(tileRoot, style.ToLowerInvariant()))) return true;
            return false;
        }

        private void BuildIfNeeded()
        {
            string workRoot = null;
            try
            {
                if (IsMapAvailable()) return;
                if (OpenIvEditMode.IsActive())
                {
                    Log("Carte native ignorée : OpenIV est en mode édition. Ferme cette session puis relance RPH pour générer la carte locale.");
                    return;
                }
                string updateRpf = new[]
                {
                    Path.Combine(gameRoot, "mods", "update", "update.rpf"),
                    Path.Combine(gameRoot, "update", "update.rpf")
                }.FirstOrDefault(File.Exists);
                if (String.IsNullOrEmpty(updateRpf)) throw new FileNotFoundException("Aucune archive update.rpf trouvée (lecture seule) dans mods\\update ou update.");
                if (!File.Exists(rageCliPath)) throw new FileNotFoundException("Outil RAGE CLI absent : " + rageCliPath);

                workRoot = Path.Combine(dataRoot, "work", "map-" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
                string archiveRoot = Path.Combine(workRoot, "archive");
                string textureRoot = Path.Combine(workRoot, "textures");
                Directory.CreateDirectory(archiveRoot);
                Directory.CreateDirectory(textureRoot);
                Directory.CreateDirectory(keyCache);
                Directory.CreateDirectory(Path.Combine(dataRoot, "map"));
                Log("Lecture seule des textures minimap de GTA V Legacy pour préparer la Live Map.");
                rageCli.Run(600000, delegate { return stopping; }, "extract", updateRpf, "x64/data/cdimages/scaleform_generic.rpf", "-o", archiveRoot);
                string scaleform = FindFile(archiveRoot, "scaleform_generic.rpf");
                if (String.IsNullOrEmpty(scaleform)) throw new FileNotFoundException("scaleform_generic.rpf introuvable après extraction locale.");

                string[] images = new string[6];
                for (int row = 0; row < 3; row++)
                    for (int column = 0; column < 2; column++)
                    {
                        if (stopping) throw new OperationCanceledException();
                        string name = "minimap_sea_" + row + "_" + column + ".ytd";
                        string output = Path.Combine(textureRoot, row + "-" + column);
                        Directory.CreateDirectory(output);
                        rageCli.Run(600000, delegate { return stopping; }, "textures", scaleform, name, "--output", output, "--format", "png");
                        string png = FindFile(output, Path.GetFileNameWithoutExtension(name) + ".png");
                        if (String.IsNullOrEmpty(png)) throw new FileNotFoundException("Texture GTA V manquante : " + name);
                        images[row * 2 + column] = png;
                    }
                GenerateTilePyramid(images, dataRoot, DateTime.UtcNow, delegate { return stopping; });
                Log("Carte GTA V locale prête (tuiles créées depuis les six textures minimap_sea).");
                if (changed != null) changed();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log("Génération de la carte locale impossible : " + ex.Message); }
            finally
            {
                if (workRoot != null)
                {
                    string safeRoot = Path.GetFullPath(dataRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    string target = Path.GetFullPath(workRoot);
                    if (target.StartsWith(safeRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target))
                        try { Directory.Delete(target, true); } catch { }
                }
            }
        }

        internal static Dictionary<string, object> GenerateTilePyramid(string[] imagePaths, string localDataRoot, DateTime generatedAt, Func<bool> isCancelled = null)
        {
            if (imagePaths == null || imagePaths.Length != 6) throw new ArgumentException("Six minimap textures are required.", "imagePaths");
            string dataRoot = Path.GetFullPath(localDataRoot);
            Bitmap[,] source = new Bitmap[3, 2];
            try
            {
                int sourceTileSize = 0;
                for (int i = 0; i < imagePaths.Length; i++)
                {
                    Bitmap image = new Bitmap(imagePaths[i]);
                    if (image.Width != image.Height || sourceTileSize != 0 && image.Width != sourceTileSize)
                    { image.Dispose(); throw new InvalidDataException("The six source map tiles must be square and have the same resolution."); }
                    sourceTileSize = image.Width;
                    source[i / 2, i % 2] = image;
                }
                int sourceWidth = sourceTileSize * 2;
                int sourceHeight = sourceTileSize * 3;
                int zoomWidth = sourceWidth;
                if (zoomWidth < TileSize || zoomWidth % TileSize != 0 || !IsPowerOfTwo(zoomWidth / TileSize))
                    throw new InvalidDataException("Native minimap width must produce a power-of-two 256px tile grid.");
                int maxZoom = (int)Math.Round(Math.Log(zoomWidth / TileSize, 2));
                if (maxZoom > 8) throw new InvalidDataException("Native map resolution exceeds the supported tile limit.");

                string tileRoot = Path.Combine(dataRoot, "map-tiles", "game");
                for (int zoom = maxZoom; zoom >= 0; zoom--)
                {
                    int width = TileSize * (1 << zoom);
                    int height = (int)Math.Round(width * sourceHeight / (double)sourceWidth);
                    double sourcePerOutputPixel = sourceWidth / (double)width;
                    int tileCountX = width / TileSize;
                    int tileCountY = (int)Math.Ceiling(height / (double)TileSize);
                    string zoomRoot = Path.Combine(tileRoot, zoom.ToString(CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(zoomRoot);
                    for (int y = 0; y < tileCountY; y++)
                        for (int x = 0; x < tileCountX; x++)
                        {
                            if (isCancelled != null && isCancelled()) throw new OperationCanceledException();
                            RectangleF tileWorld = new RectangleF((float)(x * TileSize * sourcePerOutputPixel),
                                (float)(y * TileSize * sourcePerOutputPixel), (float)(TileSize * sourcePerOutputPixel), (float)(TileSize * sourcePerOutputPixel));
                            using (Bitmap tile = new Bitmap(TileSize, TileSize, PixelFormat.Format24bppRgb))
                            using (Graphics graphics = Graphics.FromImage(tile))
                            {
                                graphics.Clear(Color.FromArgb(17, 19, 16));
                                graphics.CompositingQuality = CompositingQuality.HighQuality;
                                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                graphics.SmoothingMode = SmoothingMode.HighQuality;
                                DrawMapTile(graphics, source, sourceTileSize, sourceWidth, sourceHeight, tileWorld, sourcePerOutputPixel);
                                string path = Path.Combine(zoomRoot, x + "-" + y + ".jpg");
                                SaveJpeg(tile, path, 92L);
                            }
                        }
                }

                Dictionary<string, object> prior = ReadJson(Path.Combine(dataRoot, "map", "map.json"));
                List<string> styles = StringList(Value(prior, "styles"));
                if (!styles.Contains("game", StringComparer.OrdinalIgnoreCase)) styles.Add("game");
                Dictionary<string, object> metadata = new Dictionary<string, object>
                {
                    { "source", "GTA V Legacy local minimap textures" },
                    { "sourceLabel", "GTA V Legacy · six tuiles minimap_sea natives" },
                    { "attribution", "Carte assemblée depuis les textures minimap locales de GTA V Legacy" },
                    { "width", sourceWidth }, { "height", sourceHeight }, { "imageAspect", sourceHeight / (double)sourceWidth },
                    { "minZoom", 0 }, { "maxZoom", maxZoom }, { "styles", styles }, { "bounds", Bounds },
                    { "tileMatrixScale", 1 }, { "tileScheme", "native" }, { "tileExtension", "jpg" },
                    { "calibrated", true }, { "generatedAt", generatedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) }
                };
                WriteJsonAtomic(Path.Combine(dataRoot, "map", "map.json"), metadata);
                return metadata;
            }
            finally
            {
                for (int row = 0; row < 3; row++) for (int column = 0; column < 2; column++) if (source[row, column] != null) source[row, column].Dispose();
            }
        }

        private static void DrawMapTile(Graphics graphics, Bitmap[,] source, int sourceTileSize, int sourceWidth, int sourceHeight,
            RectangleF tileWorld, double sourcePerOutputPixel)
        {
            float worldLeft = tileWorld.Left, worldTop = tileWorld.Top;
            float worldRight = Math.Min(sourceWidth, tileWorld.Right), worldBottom = Math.Min(sourceHeight, tileWorld.Bottom);
            if (worldRight <= worldLeft || worldBottom <= worldTop) return;
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 2; column++)
                {
                    float sourceLeft = column * sourceTileSize, sourceTop = row * sourceTileSize;
                    float left = Math.Max(worldLeft, sourceLeft), top = Math.Max(worldTop, sourceTop);
                    float right = Math.Min(worldRight, sourceLeft + sourceTileSize), bottom = Math.Min(worldBottom, sourceTop + sourceTileSize);
                    if (right <= left || bottom <= top) continue;
                    RectangleF sourceRect = new RectangleF(left - sourceLeft, top - sourceTop, right - left, bottom - top);
                    RectangleF destRect = new RectangleF((float)((left - worldLeft) / sourcePerOutputPixel),
                        (float)((top - worldTop) / sourcePerOutputPixel), (float)((right - left) / sourcePerOutputPixel),
                        (float)((bottom - top) / sourcePerOutputPixel));
                    graphics.DrawImage(source[row, column], destRect, sourceRect, GraphicsUnit.Pixel);
                }
        }

        private static void SaveJpeg(Bitmap image, string path, long quality)
        {
            ImageCodecInfo encoder = ImageCodecInfo.GetImageEncoders().First(item => item.MimeType == "image/jpeg");
            using (EncoderParameters parameters = new EncoderParameters(1))
            {
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                image.Save(path, encoder, parameters);
            }
        }

        private static bool IsPowerOfTwo(int value) { return value > 0 && (value & (value - 1)) == 0; }

        private static string FindFile(string root, string name)
        {
            if (!Directory.Exists(root)) return null;
            Stack<string> pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                string file = Directory.GetFiles(directory).FirstOrDefault(path => String.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
                if (file != null) return file;
                foreach (string child in Directory.GetDirectories(directory)) pending.Push(child);
            }
            return null;
        }

        private static Dictionary<string, object> ReadJson(string path)
        {
            try { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8)) ?? new Dictionary<string, object>(); }
            catch { return new Dictionary<string, object>(); }
        }

        private static List<string> StringList(object value)
        {
            List<string> result = new List<string>();
            IEnumerable rows = value as IEnumerable;
            if (rows != null && !(value is string)) foreach (object row in rows) { string item = Convert.ToString(row, CultureInfo.InvariantCulture); if (!String.IsNullOrEmpty(item)) result.Add(item); }
            return result;
        }

        private static object Value(IDictionary<string, object> values, string name)
        {
            object value;
            return values != null && values.TryGetValue(name, out value) ? value : null;
        }

        private static void WriteJsonAtomic(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(value), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }

        private void Log(string message) { if (log != null) log(message); }

        public void Dispose()
        {
            stopping = true;
            if (worker != null && worker.IsAlive) worker.Join(1500);
        }
    }
}
