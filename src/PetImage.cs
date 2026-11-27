// 桌宠图片解码：WIC 解码、GIF 帧合成、帧缓存（预乘 Alpha 的 BGRA 像素）
// 作者：HenryWu
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CosmicDeskPet
{
    /// <summary>一帧完整画面（已合成），像素为 Pbgra32，行距 = Width*4</summary>
    internal sealed class PetFrame
    {
        public byte[] Pixels;
        public int Width, Height;
        public int DelayMs;
    }

    internal sealed class PetImage
    {
        public const long MemoryLimit = 512L * 1024 * 1024;
        public const int GifCacheSide = 512;
        public const int GifCacheSideSmall = 256;
        public const int StaticCacheSide = 1024;

        public string Path;
        public int SourceWidth, SourceHeight;   // 原始尺寸（用于计算默认显示尺寸）
        public int CacheWidth, CacheHeight;     // 缓存帧尺寸
        public bool Animated;                   // 是否动图（多帧 GIF）
        public bool Complete;                   // 所有帧是否已解码完成
        public List<PetFrame> Frames = new List<PetFrame>();
        public GifCompositor Stream;            // 流式模式（内存超限时边播边解码），否则为 null
        public int[] Delays;                    // 每帧延迟（毫秒）

        public int FrameCount { get { return Delays != null ? Delays.Length : Frames.Count; } }

        public long CacheBytes
        {
            get { long n = 0; foreach (var f in Frames) n += f.Pixels.LongLength; return n; }
        }

        /// <summary>
        /// 在后台线程加载图片。onFirst 在第一帧可用时回调，onDone 在全部完成时回调，onError 在失败时回调。
        /// 回调都在 dispatcher 所在线程执行。
        /// </summary>
        public static void LoadAsync(string path, Dispatcher dispatcher, Func<bool> isCurrent,
            Action<PetImage> onFirst, Action<PetImage> onDone, Action<string> onError)
        {
            var t = new Thread(() =>
            {
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    Load(path, bytes, dispatcher, isCurrent, onFirst, onDone);
                }
                catch (Exception ex)
                {
                    var msg = ex.Message;
                    dispatcher.BeginInvoke(new Action(() => { if (isCurrent()) onError(msg); }));
                }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Name = "PetImageLoader";
            t.Start();
        }

        private static void Load(string path, byte[] bytes, Dispatcher dispatcher, Func<bool> isCurrent,
            Action<PetImage> onFirst, Action<PetImage> onDone)
        {
            var ms = new MemoryStream(bytes, false);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.Default);
            if (decoder.Frames.Count == 0) throw new InvalidDataException("图片中没有可用的帧");

            var img = new PetImage { Path = path };
            bool isGif = decoder is GifBitmapDecoder;
            if (!isGif || decoder.Frames.Count <= 1)
            {
                LoadStatic(img, bytes, decoder);
                img.Complete = true;
                dispatcher.BeginInvoke(new Action(() => { if (isCurrent()) onDone(img); }));
                return;
            }

            // ---------- 多帧 GIF ----------
            var comp = new GifCompositor(decoder);
            img.Animated = true;
            img.SourceWidth = comp.Width;
            img.SourceHeight = comp.Height;
            img.Delays = comp.Delays;
            int n = comp.FrameCount;

            int side = GifCacheSide;
            Fit(comp.Width, comp.Height, side, out img.CacheWidth, out img.CacheHeight);
            if ((long)img.CacheWidth * img.CacheHeight * 4 * n > MemoryLimit)
            {
                side = GifCacheSideSmall;
                Fit(comp.Width, comp.Height, side, out img.CacheWidth, out img.CacheHeight);
            }
            bool streaming = (long)img.CacheWidth * img.CacheHeight * 4 * n > MemoryLimit;

            // 第一帧先显示
            var first = comp.Next(img.CacheWidth, img.CacheHeight);
            var preview = new PetImage
            {
                Path = path, SourceWidth = img.SourceWidth, SourceHeight = img.SourceHeight,
                CacheWidth = img.CacheWidth, CacheHeight = img.CacheHeight, Animated = true, Complete = false
            };
            preview.Frames.Add(first);
            dispatcher.BeginInvoke(new Action(() => { if (isCurrent()) onFirst(preview); }));

            if (streaming)
            {
                // 流式模式：解码器必须在使用它的线程（UI 线程）上创建
                img.Frames.Add(first);
                img.Complete = true;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!isCurrent()) return;
                    var ms2 = new MemoryStream(bytes, false);
                    var dec2 = BitmapDecoder.Create(ms2, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.Default);
                    img.Stream = new GifCompositor(dec2);
                    onDone(img);
                }));
                return;
            }

            img.Frames.Add(first);
            for (int i = 1; i < n; i++)
            {
                if (!isCurrent()) return;
                img.Frames.Add(comp.Next(img.CacheWidth, img.CacheHeight));
            }
            img.Complete = true;
            dispatcher.BeginInvoke(new Action(() => { if (isCurrent()) onDone(img); }));
        }

        private static void LoadStatic(PetImage img, byte[] bytes, BitmapDecoder decoder)
        {
            var f0 = decoder.Frames[0];
            img.SourceWidth = f0.PixelWidth;
            img.SourceHeight = f0.PixelHeight;
            Fit(f0.PixelWidth, f0.PixelHeight, StaticCacheSide, out img.CacheWidth, out img.CacheHeight);

            BitmapSource src;
            if (img.CacheWidth != f0.PixelWidth || img.CacheHeight != f0.PixelHeight)
            {
                // 解码时直接缩小，避免超大图片占用大量内存
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.StreamSource = new MemoryStream(bytes, false);
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = img.CacheWidth;
                bi.DecodePixelHeight = img.CacheHeight;
                bi.EndInit();
                src = bi;
            }
            else src = f0;

            var conv = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight;
            var px = new byte[w * h * 4];
            conv.CopyPixels(px, w * 4, 0);
            img.CacheWidth = w;
            img.CacheHeight = h;
            img.Frames.Add(new PetFrame { Pixels = px, Width = w, Height = h, DelayMs = 100 });
        }

        /// <summary>等比缩小到长边不超过 side（不放大）</summary>
        public static void Fit(int w, int h, int side, out int fw, out int fh)
        {
            if (w <= side && h <= side) { fw = w; fh = h; return; }
            double s = Math.Min((double)side / w, (double)side / h);
            fw = Math.Max(1, (int)Math.Round(w * s));
            fh = Math.Max(1, (int)Math.Round(h * s));
        }
    }

    /// <summary>GIF 顺序合成器：处理帧偏移、处置方式、延迟</summary>
    internal sealed class GifCompositor
    {
        private readonly BitmapDecoder _decoder;
        private readonly byte[] _canvas;
        private byte[] _saved;
        private int _index;
        private int _prevDisposal;
        private Int32Rect _prevRect;

        public readonly int Width, Height;
        public readonly int[] Delays;
        private readonly int[] _left, _top, _disposal;

        public int FrameCount { get { return Delays.Length; } }

        public GifCompositor(BitmapDecoder decoder)
        {
            _decoder = decoder;
            int n = decoder.Frames.Count;
            Delays = new int[n];
            _left = new int[n]; _top = new int[n]; _disposal = new int[n];

            int lw = 0, lh = 0;
            try
            {
                var md = decoder.Metadata;
                if (md != null)
                {
                    lw = Convert.ToInt32(md.GetQuery("/logscrdesc/Width"));
                    lh = Convert.ToInt32(md.GetQuery("/logscrdesc/Height"));
                }
            }
            catch { }

            int maxW = 0, maxH = 0;
            for (int i = 0; i < n; i++)
            {
                var f = decoder.Frames[i];
                var md = f.Metadata as BitmapMetadata;
                _left[i] = Query(md, "/imgdesc/Left", 0);
                _top[i] = Query(md, "/imgdesc/Top", 0);
                _disposal[i] = Query(md, "/grctlext/Disposal", 0);
                int delay = Query(md, "/grctlext/Delay", 10) * 10;
                Delays[i] = delay <= 10 ? 100 : delay;   // 与浏览器一致：≤10ms 按 100ms
                maxW = Math.Max(maxW, _left[i] + f.PixelWidth);
                maxH = Math.Max(maxH, _top[i] + f.PixelHeight);
            }
            if (lw <= 0 || lh <= 0) { lw = maxW; lh = maxH; }
            Width = Math.Max(1, lw);
            Height = Math.Max(1, lh);
            _canvas = new byte[Width * Height * 4];
        }

        private static int Query(BitmapMetadata md, string q, int def)
        {
            try
            {
                if (md == null) return def;
                var v = md.GetQuery(q);
                return v == null ? def : Convert.ToInt32(v);
            }
            catch { return def; }
        }

        /// <summary>合成下一帧并缩放到指定尺寸。播放到末尾后自动从头开始。</summary>
        public PetFrame Next(int outW, int outH)
        {
            int i = _index;
            if (i == 0)
            {
                Array.Clear(_canvas, 0, _canvas.Length);
                _prevDisposal = 0;
                _saved = null;
            }
            else
            {
                // 处理上一帧的处置方式
                if (_prevDisposal == 2) ClearRect(_prevRect);
                else if (_prevDisposal == 3 && _saved != null) Buffer.BlockCopy(_saved, 0, _canvas, 0, _canvas.Length);
            }

            var frame = _decoder.Frames[i];
            int fw = frame.PixelWidth, fh = frame.PixelHeight;
            var rect = new Int32Rect(_left[i], _top[i], fw, fh);
            if (_disposal[i] == 3)
            {
                if (_saved == null) _saved = new byte[_canvas.Length];
                Buffer.BlockCopy(_canvas, 0, _saved, 0, _canvas.Length);
            }

            var conv = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            var px = new byte[fw * fh * 4];
            conv.CopyPixels(px, fw * 4, 0);
            DrawOver(px, rect);

            _prevDisposal = _disposal[i];
            _prevRect = rect;
            _index = (i + 1) % FrameCount;

            byte[] outPx;
            if (outW == Width && outH == Height) outPx = (byte[])_canvas.Clone();
            else outPx = Resampler.Downscale(_canvas, Width, Height, outW, outH);
            return new PetFrame { Pixels = outPx, Width = outW, Height = outH, DelayMs = Delays[i] };
        }

        private void ClearRect(Int32Rect r)
        {
            int x0 = Math.Max(0, r.X), y0 = Math.Max(0, r.Y);
            int x1 = Math.Min(Width, r.X + r.Width), y1 = Math.Min(Height, r.Y + r.Height);
            if (x1 <= x0) return;
            for (int y = y0; y < y1; y++)
                Array.Clear(_canvas, (y * Width + x0) * 4, (x1 - x0) * 4);
        }

        private void DrawOver(byte[] px, Int32Rect r)
        {
            for (int y = 0; y < r.Height; y++)
            {
                int cy = r.Y + y;
                if (cy < 0 || cy >= Height) continue;
                for (int x = 0; x < r.Width; x++)
                {
                    int cx = r.X + x;
                    if (cx < 0 || cx >= Width) continue;
                    int s = (y * r.Width + x) * 4;
                    int a = px[s + 3];
                    if (a == 0) continue;
                    int d = (cy * Width + cx) * 4;
                    if (a == 255)
                    {
                        _canvas[d] = px[s]; _canvas[d + 1] = px[s + 1]; _canvas[d + 2] = px[s + 2]; _canvas[d + 3] = 255;
                    }
                    else
                    {
                        int inv = 255 - a;
                        for (int k = 0; k < 4; k++)
                            _canvas[d + k] = (byte)(px[s + k] + (_canvas[d + k] * inv + 127) / 255);
                    }
                }
            }
        }
    }

    /// <summary>面积平均缩小（预乘 Alpha 像素，结果质量高且无锯齿）</summary>
    internal static class Resampler
    {
        public static byte[] Downscale(byte[] src, int sw, int sh, int dw, int dh)
        {
            int[][] xi; float[][] xw; int[][] yi; float[][] yw;
            Weights(sw, dw, out xi, out xw);
            Weights(sh, dh, out yi, out yw);

            // 水平方向
            var tmp = new float[sh * dw * 4];
            for (int y = 0; y < sh; y++)
            {
                int srow = y * sw * 4, trow = y * dw * 4;
                for (int x = 0; x < dw; x++)
                {
                    float b = 0, g = 0, r = 0, a = 0;
                    var ii = xi[x]; var ww = xw[x];
                    for (int k = 0; k < ii.Length; k++)
                    {
                        int s = srow + ii[k] * 4; float w = ww[k];
                        b += src[s] * w; g += src[s + 1] * w; r += src[s + 2] * w; a += src[s + 3] * w;
                    }
                    int t = trow + x * 4;
                    tmp[t] = b; tmp[t + 1] = g; tmp[t + 2] = r; tmp[t + 3] = a;
                }
            }
            // 垂直方向
            var dst = new byte[dw * dh * 4];
            for (int y = 0; y < dh; y++)
            {
                var ii = yi[y]; var ww = yw[y];
                int drow = y * dw * 4;
                for (int x = 0; x < dw * 4; x++)
                {
                    float v = 0;
                    for (int k = 0; k < ii.Length; k++) v += tmp[ii[k] * dw * 4 + x] * ww[k];
                    int iv = (int)(v + 0.5f);
                    dst[drow + x] = (byte)(iv < 0 ? 0 : iv > 255 ? 255 : iv);
                }
            }
            return dst;
        }

        private static void Weights(int srcLen, int dstLen, out int[][] idx, out float[][] wts)
        {
            idx = new int[dstLen][];
            wts = new float[dstLen][];
            double scale = (double)srcLen / dstLen;
            for (int d = 0; d < dstLen; d++)
            {
                double start = d * scale, end = (d + 1) * scale;
                if (scale < 1)
                {
                    // 放大：最近两点线性插值（本程序中很少用到）
                    double c = (d + 0.5) * scale - 0.5;
                    int s0 = (int)Math.Floor(c); double f = c - s0;
                    int a = Math.Max(0, Math.Min(srcLen - 1, s0)), b = Math.Max(0, Math.Min(srcLen - 1, s0 + 1));
                    idx[d] = new[] { a, b };
                    wts[d] = new[] { (float)(1 - f), (float)f };
                    continue;
                }
                int s1 = (int)Math.Floor(start), s2 = Math.Min(srcLen, (int)Math.Ceiling(end));
                var li = new List<int>(); var lw = new List<float>();
                for (int s = s1; s < s2; s++)
                {
                    double w = Math.Min(end, s + 1) - Math.Max(start, s);
                    if (w <= 0) continue;
                    li.Add(s); lw.Add((float)(w / scale));
                }
                idx[d] = li.ToArray();
                wts[d] = lw.ToArray();
            }
        }
    }
}
