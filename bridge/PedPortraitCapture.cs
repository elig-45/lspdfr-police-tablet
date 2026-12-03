using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Rage;
using Rage.Native;
using D3DDevice = SlimDX.Direct3D11.Device;
using D3DDeviceContext = SlimDX.Direct3D11.DeviceContext;
using D3DResource = SlimDX.Direct3D11.Resource;
using D3DSwapChain = SlimDX.DXGI.SwapChain;
using D3DTexture2D = SlimDX.Direct3D11.Texture2D;

namespace LSPDFRMobileCommandBridge
{
    // GTA keeps REGISTER_PEDHEADSHOT textures inside its renderer. Render the native texture
    // briefly, read only that 128x128 back-buffer area, then publish it as a local PNG.
    internal static class PedPortraitCapture
    {
        private const int PortraitSide = 128;
        private const int PortraitMargin = 24;
        private const int MaxQueued = 4;
        private static readonly object gate = new object();
        private static readonly Queue<Job> queue = new Queue<Job>();
        private static Job active;
        private static bool started;
        private static int frameLeft;
        private static int frameTop;
        private static int frameSide;

        private sealed class Job
        {
            internal Ped Ped;
            internal uint PedHandle;
            internal int HeadshotHandle;
            internal string LookupId;
            internal string TextureDictionary;
            internal string TargetPath;
            internal DateTime Deadline;
            internal bool ReadyToDraw;
            internal int DrawCount;
            internal bool CaptureStarted;
            internal bool PixelsCaptured;
            internal string FailureMessage;
            internal string Format;
        }

        internal static void Start()
        {
            lock (gate)
            {
                if (started) return;
                Game.FrameRender += OnFrameRender;
                Game.RawFrameRender += OnRawFrameRender;
                started = true;
            }
        }

        internal static void Stop()
        {
            lock (gate)
            {
                if (!started) return;
                Game.FrameRender -= OnFrameRender;
                Game.RawFrameRender -= OnRawFrameRender;
                started = false;
                queue.Clear();
                // Stop is called during plugin-domain teardown; don't call GTA natives from that thread.
                active = null;
            }
        }

        internal static void Request(Ped ped, string lookupId)
        {
            if (ped == null || String.IsNullOrWhiteSpace(lookupId)) return;
            lock (gate)
            {
                if (!started || queue.Count >= MaxQueued) return;
                queue.Enqueue(new Job
                {
                    Ped = ped,
                    PedHandle = ped.Handle.Value,
                    LookupId = lookupId,
                    TargetPath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "LSPDFRMobileCommand", "data", "portraits", "person", lookupId + ".png"),
                    Deadline = DateTime.UtcNow.AddSeconds(6)
                });
            }
        }

        // Must run on the game fiber; all GTA natives stay off the HTTP and rendering workers.
        internal static void Pump()
        {
            Job job;
            lock (gate)
            {
                if (!started) return;
                if (active == null && queue.Count > 0) active = queue.Dequeue();
                job = active;
            }
            if (job == null) return;
            try
            {
                if (!String.IsNullOrEmpty(job.FailureMessage))
                {
                    Complete(job, false, job.FailureMessage);
                    return;
                }
                if (job.PixelsCaptured)
                {
                    Complete(job, true, null);
                    return;
                }
                if (job.CaptureStarted) return;
                if (DateTime.UtcNow >= job.Deadline || job.Ped == null || !job.Ped.Exists() || job.Ped.Handle != job.PedHandle)
                {
                    Complete(job, false, "Ped headshot expired before the ID image could be captured.");
                    return;
                }

                if (job.HeadshotHandle == 0)
                {
                    job.HeadshotHandle = NativeFunction.CallByName<int>("REGISTER_PEDHEADSHOT", job.Ped);
                    if (job.HeadshotHandle <= 0) return;
                }

                if (!NativeFunction.CallByName<bool>("IS_PEDHEADSHOT_VALID", job.HeadshotHandle) ||
                    !NativeFunction.CallByName<bool>("IS_PEDHEADSHOT_READY", job.HeadshotHandle)) return;
                if (String.IsNullOrEmpty(job.TextureDictionary))
                    job.TextureDictionary = Convert.ToString(NativeFunction.CallByName(
                        "GET_PEDHEADSHOT_TXD_STRING", typeof(string), job.HeadshotHandle));
                if (String.IsNullOrEmpty(job.TextureDictionary)) return;
                lock (gate) if (System.Object.ReferenceEquals(active, job)) job.ReadyToDraw = true;
            }
            catch (Exception ex) { SignalFailure(job, "Could not prepare GTA ped headshot: " + ex.Message); }
        }

        private static void OnFrameRender(object sender, GraphicsEventArgs args)
        {
            Job job;
            lock (gate)
            {
                job = active;
                if (!started || job == null || !job.ReadyToDraw || job.CaptureStarted) return;
            }

            try
            {
                Size resolution = Game.Resolution;
                if (resolution.Width < 320 || resolution.Height < 240) throw new InvalidOperationException("GTA render surface is too small.");
                frameSide = Math.Min(PortraitSide, Math.Min(resolution.Width, resolution.Height) / 5);
                frameLeft = PortraitMargin;
                frameTop = PortraitMargin;
                if (frameLeft + frameSide > resolution.Width || frameTop + frameSide > resolution.Height)
                    throw new InvalidOperationException("GTA portrait capture area is outside the render surface.");

                float x = (frameLeft + frameSide / 2f) / resolution.Width;
                float y = (frameTop + frameSide / 2f) / resolution.Height;
                float width = (float)frameSide / resolution.Width;
                float height = (float)frameSide / resolution.Height;
                NativeFunction.CallByName<int>("DRAW_SPRITE", job.TextureDictionary, job.TextureDictionary,
                    x, y, width, height, 0f, 255, 255, 255, 255);
                lock (gate) if (System.Object.ReferenceEquals(active, job)) job.DrawCount++;
            }
            catch (Exception ex) { SignalFailure(job, "Could not render GTA ped headshot: " + ex.Message); }
        }

        private static void OnRawFrameRender(object sender, GraphicsEventArgs args)
        {
            Job job;
            lock (gate)
            {
                job = active;
                if (!started || job == null || job.DrawCount < 2 || job.CaptureStarted) return;
                job.CaptureStarted = true;
            }

            try
            {
                int capturedSide = frameSide;
                byte[] pixels = ReadPortraitPixels(frameLeft, frameTop, capturedSide);
                lock (gate) if (System.Object.ReferenceEquals(active, job)) job.PixelsCaptured = true;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(job.TargetPath));
                        string temporary = job.TargetPath + ".tmp";
                        using (Bitmap bitmap = new Bitmap(capturedSide, capturedSide, PixelFormat.Format32bppArgb))
                        {
                            Rectangle bounds = new Rectangle(0, 0, capturedSide, capturedSide);
                            BitmapData data = bitmap.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                            try
                            {
                                int bytesPerRow = capturedSide * 4;
                                for (int row = 0; row < capturedSide; row++)
                                    Marshal.Copy(pixels, row * bytesPerRow, IntPtr.Add(data.Scan0, row * data.Stride), bytesPerRow);
                                if (job.Format.StartsWith("R8G8B8A8", StringComparison.Ordinal))
                                {
                                    byte[] rowPixels = new byte[bytesPerRow];
                                    for (int row = 0; row < capturedSide; row++)
                                    {
                                        System.Buffer.BlockCopy(pixels, row * bytesPerRow, rowPixels, 0, bytesPerRow);
                                        for (int column = 0; column < bytesPerRow; column += 4)
                                        {
                                            byte blue = rowPixels[column];
                                            rowPixels[column] = rowPixels[column + 2];
                                            rowPixels[column + 2] = blue;
                                        }
                                        Marshal.Copy(rowPixels, 0, IntPtr.Add(data.Scan0, row * data.Stride), bytesPerRow);
                                    }
                                }
                            }
                            finally { bitmap.UnlockBits(data); }
                            using (FileStream output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                                bitmap.Save(output, ImageFormat.Png);
                        }
                        if (File.Exists(job.TargetPath)) File.Delete(job.TargetPath);
                        File.Move(temporary, job.TargetPath);
                        TrafficControl.SetPortrait(job.LookupId, "/portraits/person/" + job.LookupId + ".png");
                        Bridge.Log("Captured native GTA headshot for lookup " + job.LookupId + ".");
                    }
                    catch (Exception ex)
                    {
                        try { if (File.Exists(job.TargetPath + ".tmp")) File.Delete(job.TargetPath + ".tmp"); } catch { }
                        Bridge.Log("Could not publish GTA ped headshot: " + ex.Message);
                    }
                });
            }
            catch (Exception ex) { SignalFailure(job, "Could not capture GTA ped headshot: " + ex.Message); }
        }

        private static byte[] ReadPortraitPixels(int left, int top, int side)
        {
            IntPtr devicePointer = Rage.Graphics.GetDevice();
            IntPtr swapChainPointer = Rage.Graphics.GetSwapChain();
            if (devicePointer == IntPtr.Zero || swapChainPointer == IntPtr.Zero)
                throw new InvalidOperationException("RAGE did not expose its active Direct3D device.");

            // FromPointer wraps and releases its pointer; retain an extra COM reference so the
            // wrappers cannot release RAGE's renderer-owned device or swap chain.
            Marshal.AddRef(devicePointer);
            Marshal.AddRef(swapChainPointer);
            using (D3DDevice device = D3DDevice.FromPointer(devicePointer))
            using (D3DSwapChain swapChain = D3DSwapChain.FromPointer(swapChainPointer))
            using (D3DTexture2D backBuffer = D3DResource.FromSwapChain<D3DTexture2D>(swapChain, 0))
            using (D3DDeviceContext context = device.ImmediateContext)
            {
                SlimDX.Direct3D11.Texture2DDescription source = backBuffer.Description;
                if (source.SampleDescription.Count != 1 || left < 0 || top < 0 || left + side > source.Width || top + side > source.Height)
                    throw new InvalidOperationException("Unsupported GTA back-buffer dimensions.");
                SlimDX.Direct3D11.Texture2DDescription stagingDescription = new SlimDX.Direct3D11.Texture2DDescription
                {
                    Width = side,
                    Height = side,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = source.Format,
                    SampleDescription = new SlimDX.DXGI.SampleDescription(1, 0),
                    Usage = SlimDX.Direct3D11.ResourceUsage.Staging,
                    BindFlags = SlimDX.Direct3D11.BindFlags.None,
                    CpuAccessFlags = SlimDX.Direct3D11.CpuAccessFlags.Read,
                    OptionFlags = SlimDX.Direct3D11.ResourceOptionFlags.None
                };
                using (D3DTexture2D staging = new D3DTexture2D(device, stagingDescription))
                {
                    Job job;
                    lock (gate) job = active;
                    if (job != null) job.Format = source.Format.ToString();
                    SlimDX.Direct3D11.ResourceRegion region = new SlimDX.Direct3D11.ResourceRegion(left, top, 0, left + side, top + side, 1);
                    context.CopySubresourceRegion(staging, 0, region, backBuffer, 0, 0, 0, 0);
                    SlimDX.DataBox mapped = context.MapSubresource(staging, 0, SlimDX.Direct3D11.MapMode.Read, SlimDX.Direct3D11.MapFlags.None);
                    try
                    {
                        int rowBytes = side * 4;
                        byte[] result = new byte[rowBytes * side];
                        for (int row = 0; row < side; row++)
                            Marshal.Copy(IntPtr.Add(mapped.Data.DataPointer, row * mapped.RowPitch), result, row * rowBytes, rowBytes);
                        return result;
                    }
                    finally { context.UnmapSubresource(staging, 0); }
                }
            }
        }

        private static void Complete(Job job, bool success, string message)
        {
            int headshot = job == null ? 0 : job.HeadshotHandle;
            if (headshot > 0)
            {
                try { NativeFunction.CallByName<int>("UNREGISTER_PEDHEADSHOT", headshot); }
                catch (Exception ex) { Bridge.Log("Could not release GTA ped headshot: " + ex.Message); }
            }
            lock (gate)
            {
                if (System.Object.ReferenceEquals(active, job)) active = null;
            }
            if (!success && !String.IsNullOrEmpty(message)) Bridge.Log(message);
        }

        private static void SignalFailure(Job job, string message)
        {
            if (job == null) return;
            lock (gate) if (System.Object.ReferenceEquals(active, job)) job.FailureMessage = message;
        }
    }
}
