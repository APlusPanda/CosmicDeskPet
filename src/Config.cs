// 配置项与读写（%AppData%\CosmicDeskPet\CosmicDeskPet.conf，UTF-8，key=value）
// 作者：HenryWu
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CosmicDeskPet
{
    internal enum ImageSource { PetGif = 0, Custom = 1 }
    internal enum ClickEffect { None = 0, Jump = 1, Flip = 2, SpeedUp = 3, ZoomUp = 4 }
    internal enum MoveMode { None = 0, LeftRight = 1, FollowMouse = 2 }

    internal sealed class Config
    {
        public ImageSource Source = ImageSource.Custom;
        public string CustomPath = "";
        public bool Mirror;
        public double Speed = 1.0;
        public double ScaleValue = 100;      // 缩放滑块值 0~200，100 为默认尺寸
        public bool PassThrough = true;
        public ClickEffect Click = ClickEffect.None;
        public MoveMode Move = MoveMode.None;
        public int FollowSpeed = 50;
        public int MoveRange = 100;
        public int MoveSpeed = 10;
        public bool EdgeFlip = true;
        public int Opacity = 100;
        public string Monitor = "";          // 显示器设备名，如 \\.\DISPLAY1
        public bool HasPosition;             // 是否保存过位置（锚点）
        public int PosX, PosY;               // 桌宠左上角（锚点），物理像素，虚拟屏幕坐标
        public bool NoMinimizeTip;

        public Config Clone() { return (Config)MemberwiseClone(); }

        /// <summary>把另一份配置的所有字段复制到本对象（保持对象引用不变）</summary>
        public void CopyFrom(Config o)
        {
            foreach (var f in typeof(Config).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                f.SetValue(this, f.GetValue(o));
        }

        // ---------- 路径 ----------
        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CosmicDeskPet"); }
        }

        public static string FilePath { get { return Path.Combine(Dir, "CosmicDeskPet.conf"); } }

        public static string ExeDir
        {
            get { return Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location); }
        }

        /// <summary>查找程序目录下的 pet.gif / pet.gif.gif（不区分大小写），找不到返回 null</summary>
        public static string FindPetGif()
        {
            try
            {
                foreach (var f in Directory.GetFiles(ExeDir))
                {
                    var name = Path.GetFileName(f);
                    if (string.Equals(name, "pet.gif", StringComparison.OrdinalIgnoreCase)) return f;
                }
                foreach (var f in Directory.GetFiles(ExeDir))
                {
                    var name = Path.GetFileName(f);
                    if (string.Equals(name, "pet.gif.gif", StringComparison.OrdinalIgnoreCase)) return f;
                }
            }
            catch { }
            return null;
        }

        /// <summary>当前配置实际使用的图片路径，没有则返回 null</summary>
        public string ResolveImagePath()
        {
            if (Source == ImageSource.PetGif) return FindPetGif();
            if (!string.IsNullOrEmpty(CustomPath) && File.Exists(CustomPath)) return CustomPath;
            return null;
        }

        // ---------- 读写 ----------
        public static bool Exists() { return File.Exists(FilePath); }

        public static Config Load()
        {
            var c = new Config();
            Dictionary<string, string> d;
            try
            {
                d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
            }
            catch { return c; }

            c.Source = (ImageSource)Int(d, "Source", 1, 0, 1);
            c.CustomPath = Str(d, "CustomPath", "");
            c.Mirror = Bool(d, "Mirror", false);
            c.Speed = Math.Round(Dbl(d, "Speed", 1.0, 0.01, 10.0), 2);
            c.ScaleValue = Dbl(d, "ScaleValue", 100, 0, 200);
            c.PassThrough = Bool(d, "PassThrough", true);
            c.Click = (ClickEffect)Int(d, "ClickEffect", 0, 0, 4);
            c.Move = (MoveMode)Int(d, "MoveMode", 0, 0, 2);
            c.FollowSpeed = Int(d, "FollowSpeed", 50, 5, 100);
            c.MoveRange = Int(d, "MoveRange", 100, 5, 100);
            c.MoveSpeed = Int(d, "MoveSpeed", 10, 5, 100);
            c.EdgeFlip = Bool(d, "EdgeFlip", true);
            c.Opacity = Int(d, "Opacity", 100, 5, 100);
            c.Monitor = Str(d, "Monitor", "");
            c.HasPosition = Bool(d, "HasPosition", false);
            c.PosX = Int(d, "PosX", 0, int.MinValue, int.MaxValue);
            c.PosY = Int(d, "PosY", 0, int.MinValue, int.MaxValue);
            c.NoMinimizeTip = Bool(d, "NoMinimizeTip", false);
            return c;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var inv = CultureInfo.InvariantCulture;
                var sb = new StringBuilder();
                sb.AppendLine("# 宇宙桌宠 配置文件（UTF-8）");
                sb.AppendLine("Source=" + (int)Source);
                sb.AppendLine("CustomPath=" + (CustomPath ?? ""));
                sb.AppendLine("Mirror=" + (Mirror ? 1 : 0));
                sb.AppendLine("Speed=" + Speed.ToString("0.00", inv));
                sb.AppendLine("ScaleValue=" + ScaleValue.ToString("0.####", inv));
                sb.AppendLine("PassThrough=" + (PassThrough ? 1 : 0));
                sb.AppendLine("ClickEffect=" + (int)Click);
                sb.AppendLine("MoveMode=" + (int)Move);
                sb.AppendLine("FollowSpeed=" + FollowSpeed);
                sb.AppendLine("MoveRange=" + MoveRange);
                sb.AppendLine("MoveSpeed=" + MoveSpeed);
                sb.AppendLine("EdgeFlip=" + (EdgeFlip ? 1 : 0));
                sb.AppendLine("Opacity=" + Opacity);
                sb.AppendLine("Monitor=" + (Monitor ?? ""));
                sb.AppendLine("HasPosition=" + (HasPosition ? 1 : 0));
                sb.AppendLine("PosX=" + PosX);
                sb.AppendLine("PosY=" + PosY);
                sb.AppendLine("NoMinimizeTip=" + (NoMinimizeTip ? 1 : 0));
                // 先写临时文件再替换，避免写一半时断电导致配置损坏
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
            }
            catch { }
        }

        private static string Str(Dictionary<string, string> d, string k, string def)
        {
            string v; return d.TryGetValue(k, out v) ? v : def;
        }

        private static int Int(Dictionary<string, string> d, string k, int def, int min, int max)
        {
            string v; int r;
            if (!d.TryGetValue(k, out v) || !int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r)) return def;
            return Math.Max(min, Math.Min(max, r));
        }

        private static double Dbl(Dictionary<string, string> d, string k, double def, double min, double max)
        {
            string v; double r;
            if (!d.TryGetValue(k, out v) || !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r)) return def;
            if (double.IsNaN(r)) return def;
            return Math.Max(min, Math.Min(max, r));
        }

        private static bool Bool(Dictionary<string, string> d, string k, bool def)
        {
            string v;
            if (!d.TryGetValue(k, out v)) return def;
            return v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
