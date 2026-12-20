// Dirt Town minimap overlay (prototype).
// A click-through minimap at the top left of the game window; M opens a large map
// that can be dragged and zoomed, with the site's jobs listed beside it.
// Position comes from "MMPOS" lines that patched vehicle mods print to the game log
// (see install_tracker.py); the map is drawn from the site's own files: height image,
// trees, water, roads, painted ground, jobs, machines and signs.
// Builds with the C# 5 compiler that ships with Windows (see build.cmd).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

static class Num
{
    public static double P(string s) { return double.Parse(s, CultureInfo.InvariantCulture); }
    public const string F = @"(-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?)";
}

// Minimal PNG reader: 8 or 16 bit, not interlaced, no palette. Returns the first channel as 16 bit.
static class Png
{
    public static ushort[] LoadGray(string path, out int w, out int h)
    {
        byte[] d = File.ReadAllBytes(path);
        w = 0; h = 0;
        int depth = 0, ctype = 0, interlace = 0, p = 8;
        MemoryStream idat = new MemoryStream();
        while (p + 8 <= d.Length)
        {
            int len = (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3];
            string type = Encoding.ASCII.GetString(d, p + 4, 4);
            int body = p + 8;
            if (type == "IHDR")
            {
                w = (d[body] << 24) | (d[body + 1] << 16) | (d[body + 2] << 8) | d[body + 3];
                h = (d[body + 4] << 24) | (d[body + 5] << 16) | (d[body + 6] << 8) | d[body + 7];
                depth = d[body + 8]; ctype = d[body + 9]; interlace = d[body + 12];
            }
            else if (type == "IDAT") idat.Write(d, body, len);
            else if (type == "IEND") break;
            p = body + len + 4;
        }
        if (w <= 0 || h <= 0 || interlace != 0 || ctype == 3 || (depth != 8 && depth != 16))
            throw new InvalidDataException("unsupported PNG: " + path);
        int ch = ctype == 0 ? 1 : ctype == 2 ? 3 : ctype == 4 ? 2 : 4;
        int bpp = ch * depth / 8, stride = w * bpp;
        idat.Position = 2; // skip the zlib header
        byte[] raw = new byte[(stride + 1) * h];
        using (DeflateStream z = new DeflateStream(idat, CompressionMode.Decompress))
        {
            int got = 0;
            while (got < raw.Length)
            {
                int n = z.Read(raw, got, raw.Length - got);
                if (n <= 0) break;
                got += n;
            }
        }
        ushort[] o = new ushort[w * h];
        byte[] prev = new byte[stride], cur = new byte[stride];
        int pos = 0;
        for (int y = 0; y < h; y++)
        {
            int ft = raw[pos++];
            Buffer.BlockCopy(raw, pos, cur, 0, stride);
            pos += stride;
            for (int i = 0; i < stride; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0, add = 0;
                if (ft == 1) add = a;
                else if (ft == 2) add = b;
                else if (ft == 3) add = (a + b) >> 1;
                else if (ft == 4)
                {
                    int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - 2 * c);
                    add = (pa <= pb && pa <= pc) ? a : (pb <= pc ? b : c);
                }
                cur[i] = (byte)(cur[i] + add);
            }
            for (int x = 0; x < w; x++)
                o[y * w + x] = depth == 16 ? (ushort)((cur[x * bpp] << 8) | cur[x * bpp + 1]) : (ushort)(cur[x * bpp] * 257);
            byte[] t = prev; prev = cur; cur = t;
        }
        return o;
    }
}

class Road { public double Width; public bool Paved; public List<PointF> Pts = new List<PointF>(); }
class Sign { public double X, Z; public string Text; }
class Mach { public double X, Z, Yaw; public string Name; }
class Job
{
    public int Id, Mission; public string Kind = "", Name = "", Sheet = "";
    public double Pay, X, Z, SX, SZ, Yaw; public bool HasRect, Done;
}
class Mission
{
    public int Id; public string Title = "", Brief = ""; public bool Tracked, HasPos;
    public double X, Z, Pay; public List<Job> Jobs = new List<Job>();
}
class Res { public string Mat; public double R, Thick; public List<PointF> Pts; public bool Named; }
class Stroke { public byte Bit; public double R; public List<PointF> Pts = new List<PointF>(); }

class SiteMap
{
    public string Name, Path;
    public Bitmap Map;                         // null when the site has no height image we can read
    public Bitmap[] Mips = new Bitmap[0];      // Map, then half and quarter size copies for zoomed-out views
    public double X0, Z0, SX = 1024, SZ = 1024; // world extent the map view covers
    public List<Road> Roads = new List<Road>();
    public List<Sign> Signs = new List<Sign>();
    public ushort[] Ground; public int GW, GH; public double GLow, GHigh;   // the site's original height image
    public bool HeightAt(double x, double z, out double y)
    {
        y = 0;
        if (Ground == null) return false;
        double u = (x - X0) / SX * (GW - 1), v = (z - Z0) / SZ * (GH - 1);
        if (u < 0 || v < 0 || u > GW - 1 || v > GH - 1) return false;
        // the highest of the points around, so a slope never puts the player inside the hill
        int best = 0;
        for (int j = Math.Max(0, (int)v - 1); j <= Math.Min(GH - 1, (int)v + 2); j++)
            for (int i = Math.Max(0, (int)u - 1); i <= Math.Min(GW - 1, (int)u + 2); i++) best = Math.Max(best, Ground[j * GW + i]);
        y = GLow + best / 65535.0 * (GHigh - GLow);
        return true;
    }
    public List<Res> Resources = new List<Res>(); // deposits a player can dig: gravel, sand, road mix, ore
    public List<Mach> Machines = new List<Mach>();
    public List<Job> Jobs = new List<Job>();
    public List<Mission> Missions = new List<Mission>();
    public bool HasSpawn; public double SpawnX, SpawnZ;
    public string Note = "";

    const byte WOODS = 1, ROCK = 2, TRACK = 4, WATER = 8;
    static readonly Dictionary<string, Regex> rx = new Dictionary<string, Regex>();
    static readonly Regex rxTree = new Regex(@"\bx = " + Num.F + @", z = " + Num.F, RegexOptions.Compiled);
    static readonly Regex rxPt = new Regex(@"\[\s*" + Num.F + @"\s*,\s*" + Num.F, RegexOptions.Compiled);

    static Regex R(string key, bool str)
    {
        Regex r; string k = (str ? "s:" : "n:") + key;
        if (!rx.TryGetValue(k, out r))
        {
            r = new Regex(@"(?<![A-Za-z_])" + key + @"\s*=\s*" + (str ? "\"((?:[^\"\\\\]|\\\\.)*)\"" : Num.F), RegexOptions.Compiled);
            rx[k] = r;
        }
        return r;
    }
    static bool Get(string s, string key, out double v)
    {
        Match m = R(key, false).Match(s);
        v = m.Success ? Num.P(m.Groups[1].Value) : 0;
        return m.Success;
    }
    static double Get(string s, string key, double def) { double v; return Get(s, key, out v) ? v : def; }
    static string Str(string s, string key)
    {
        Match m = R(key, true).Match(s);
        return m.Success ? m.Groups[1].Value.Replace("\\n", "\n").Replace("\\\"", "\"") : "";
    }
    static List<PointF> Points(string row)
    {
        List<PointF> pts = new List<PointF>();
        int i = row.IndexOf("points = [", StringComparison.Ordinal);
        if (i < 0) return pts;
        int e = row.IndexOf("]]", i);
        foreach (Match m in rxPt.Matches(row.Substring(i, (e < 0 ? row.Length : e) - i)))
            pts.Add(new PointF((float)Num.P(m.Groups[1].Value), (float)Num.P(m.Groups[2].Value)));
        return pts;
    }
    static string Section(string text, string header)
    {
        int i = text.IndexOf("\n" + header, StringComparison.Ordinal);
        if (i < 0) return "";
        int b = text.IndexOf("\n[", i + header.Length);
        return text.Substring(i, (b < 0 ? text.Length : b) - i);
    }

    public static SiteMap Load(string name, string tomlPath)
    {
        SiteMap s = new SiteMap();
        s.Name = name; s.Path = tomlPath;
        if (tomlPath == null) { s.X0 = -512; s.Z0 = -512; s.Note = "no map image for this site"; return s; }
        string text = File.ReadAllText(tomlPath);
        string dir = System.IO.Path.GetDirectoryName(tomlPath);
        double cells, size;
        if (Get(text, "cells", out cells) && Get(text, "cell_size", out size)) { s.SX = cells * size; s.SZ = s.SX; }

        string hm = null;
        List<PointF> trees = new List<PointF>();
        List<Stroke> strokes = new List<Stroke>();
        List<double[]> waters = new List<double[]>();
        Dictionary<int, Mission> missions = new Dictionary<int, Mission>();

        foreach (string row in text.Split('\n'))
        {
            int t = row.IndexOf("tool = \"", StringComparison.Ordinal);
            if (t < 0 || t > 6) continue;
            int te = row.IndexOf('"', t + 8);
            string tool = row.Substring(t + 8, te - t - 8);
            if (tool == "tree")
            {
                Match m = rxTree.Match(row);
                if (m.Success) trees.Add(new PointF((float)Num.P(m.Groups[1].Value), (float)Num.P(m.Groups[2].Value)));
            }
            else if (tool == "paint")
            {
                string mat = Str(row, "material");
                Stroke k = new Stroke();
                k.Bit = mat == "rock" ? ROCK : TRACK; k.R = Get(row, "radius", 2) * 0.85; k.Pts = Points(row);
                if (k.Pts.Count > 0) strokes.Add(k);
                if (k.Pts.Count > 0 && mat.Length > 0 && Array.IndexOf(new string[] { "rock", "duff", "topsoil", "dirt", "asphalt", "concrete", "snow", "ice" }, mat) < 0)
                {
                    Res r = new Res(); r.Mat = mat; r.R = Get(row, "radius", 2); r.Thick = Get(row, "thickness", 1); r.Pts = k.Pts; s.Resources.Add(r);
                }
            }
            else if (tool == "profile")
            {
                // an ore seam is a cliff whose rock is the ore
                string mat = Str(row, "rock_material");
                List<PointF> pts = Points(row);
                if (mat.Length > 0 && mat != "rock" && pts.Count > 0)
                {
                    Res r = new Res(); r.Mat = mat; r.R = Math.Max(4, Get(row, "rock_depth", 8) / 2); r.Thick = Get(row, "height", 10); r.Pts = pts; s.Resources.Add(r);
                }
            }
            else if (tool == "water_level")
                waters.Add(new double[] { Get(row, "x", 0), Get(row, "z", 0), Get(row, "radius", 10), Get(row, "height", 0) });
            else if (tool == "site_rect")
            {
                Match m = Regex.Match(row, @"rect\s*=\s*\[\s*" + Num.F + @"\s*,\s*" + Num.F + @"\s*,\s*" + Num.F + @"\s*,\s*" + Num.F);
                if (m.Success)
                {
                    s.X0 = Num.P(m.Groups[1].Value); s.Z0 = Num.P(m.Groups[2].Value);
                    s.SX = Num.P(m.Groups[3].Value) - s.X0; s.SZ = Num.P(m.Groups[4].Value) - s.Z0;
                }
            }
            else if (tool == "heightmap") hm = row;
            else if (tool == "road")
            {
                Road r = new Road();
                r.Width = Get(row, "width", 6); r.Paved = Str(row, "layers") == "paved" || Str(row, "type") == "paved"; r.Pts = Points(row);
                if (r.Pts.Count > 1) s.Roads.Add(r);
            }
            else if (tool == "task_add")
            {
                Job j = new Job();
                Match id = Regex.Match(Str(row, "id"), @"(\d+)$");
                j.Id = id.Success ? int.Parse(id.Groups[1].Value) : s.Jobs.Count;
                j.Mission = (int)Get(row, "mission", 0); j.Kind = Str(row, "kind"); j.Name = Str(row, "name");
                j.Sheet = Str(row, "sheet").Replace(", {}", "").Replace("{}", "").Trim();
                j.Pay = Get(row, "pay", 0);
                j.HasRect = Get(row, "x", out j.X) & Get(row, "z", out j.Z);
                j.SX = Get(row, "sx", 0); j.SZ = Get(row, "sz", 0); j.Yaw = Get(row, "yaw_deg", 0);
                s.Jobs.Add(j);
            }
            else if (tool == "mission_set")
            {
                int id = (int)Get(row, "mission", 0);
                Mission m;
                if (!missions.TryGetValue(id, out m)) { m = new Mission(); m.Id = id; missions[id] = m; }
                string title = Str(row, "title"), brief = Str(row, "brief");
                if (title.Length > 0) m.Title = title;
                if (brief.Length > 0) m.Brief = brief;
                if (row.Contains("tracked = true")) m.Tracked = true;
            }
            else if (tool == "machine" || tool == "spawn")
            {
                string nm = tool == "spawn" ? Str(row, "machine") : Str(row, "name");
                double x = Get(row, "x", 0), z = Get(row, "z", 0);
                if (nm == "avatar") { s.HasSpawn = true; s.SpawnX = x; s.SpawnZ = z; }
                else if (nm.Length > 0) s.AddMachine(nm, x, z, Get(row, "yaw_deg", 0));
            }
            else if (tool == "prop")
            {
                string txt = Str(row, "text");
                if (txt.Length > 0) { Sign g = new Sign(); g.X = Get(row, "x", 0); g.Z = Get(row, "z", 0); g.Text = txt.Split('\n')[0].Trim(); s.Signs.Add(g); }
            }
        }

        // jobs into missions
        foreach (Job j in s.Jobs)
        {
            Mission m;
            if (!missions.TryGetValue(j.Mission, out m)) { m = new Mission(); m.Id = j.Mission; m.Title = j.Name; missions[j.Mission] = m; }
            m.Jobs.Add(j); m.Pay += j.Pay;
        }
        List<int> ids = new List<int>(missions.Keys); ids.Sort();
        foreach (int id in ids)
        {
            Mission m = missions[id];
            int n = 0;
            foreach (Job j in m.Jobs) if (j.HasRect) { m.X += j.X; m.Z += j.Z; n++; }
            if (n > 0) { m.X /= n; m.Z /= n; m.HasPos = true; }
            if (m.Title.Length == 0 && m.Jobs.Count > 0) m.Title = m.Jobs[0].Name;
            if (m.Title.Length > 0) s.Missions.Add(m);
        }

        // the older layout: [network] + [[segment]] roads, [[prop]] signs, a tree list file, [avatar]
        Dictionary<int, PointF> nodes = new Dictionary<int, PointF>();
        foreach (Match m in Regex.Matches(Section(text, "[network]"), @"\[\s*(\d+)\s*,\s*" + Num.F + @"\s*,\s*" + Num.F + @"\s*\]"))
            nodes[int.Parse(m.Groups[1].Value)] = new PointF((float)Num.P(m.Groups[2].Value), (float)Num.P(m.Groups[3].Value));
        string[] segs = text.Split(new string[] { "\n[[segment]]" }, StringSplitOptions.None);
        for (int i = 1; i < segs.Length && nodes.Count > 0; i++)
        {
            string b = segs[i]; int end = b.IndexOf("\n[");
            if (end >= 0) b = b.Substring(0, end);
            Road r = new Road();
            r.Width = Get(b, "width", 6); r.Paved = Str(b, "type") == "paved";
            Match ns = Regex.Match(b, @"nodes\s*=\s*\[([^\]]*)\]");
            if (!ns.Success) continue;
            foreach (string id in ns.Groups[1].Value.Split(','))
            {
                int n; PointF pt;
                if (int.TryParse(id.Trim(), out n) && nodes.TryGetValue(n, out pt)) r.Pts.Add(pt);
            }
            if (r.Pts.Count > 1) s.Roads.Add(r);
        }
        string[] props = text.Split(new string[] { "\n[[prop]]" }, StringSplitOptions.None);
        for (int i = 1; i < props.Length; i++)
        {
            string b = props[i]; int end = b.IndexOf("\n[");
            if (end >= 0) b = b.Substring(0, end);
            Match c = Regex.Match(b, @"center\s*=\s*\[\s*" + Num.F + @"\s*,\s*" + Num.F);
            string txt = Str(b, "text");
            if (!c.Success || txt.Length == 0) continue;
            Sign g = new Sign(); g.X = Num.P(c.Groups[1].Value); g.Z = Num.P(c.Groups[2].Value); g.Text = txt.Split('\n')[0].Trim();
            s.Signs.Add(g);
        }
        string treeFile = Str(Section(text, "[tree_list]"), "file");
        if (treeFile.Length > 0)
            try
            {
                foreach (string line in File.ReadAllLines(System.IO.Path.Combine(dir, treeFile)))
                {
                    string[] c = line.Split(',');
                    double x, z;
                    if (c.Length >= 3 && double.TryParse(c[1], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                        && double.TryParse(c[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z)) trees.Add(new PointF((float)x, (float)z));
                }
            }
            catch { }
        Match av = Regex.Match(Section(text, "[avatar]"), @"position\s*=\s*\[\s*" + Num.F + @"\s*,\s*" + Num.F);
        if (av.Success && !s.HasSpawn) { s.HasSpawn = true; s.SpawnX = Num.P(av.Groups[1].Value); s.SpawnZ = Num.P(av.Groups[2].Value); }

        if (hm != null)
        {
            double low = Get(hm, "low", 0), high = Get(hm, "high", 100), sx, sz;
            Match at = Regex.Match(hm, @"\bat\s*=\s*\[\s*" + Num.F + @"\s*,\s*" + Num.F);
            if (at.Success && Get(hm, "sx", out sx) && Get(hm, "sz", out sz))
            {
                s.SX = sx; s.SZ = sz;
                s.X0 = Num.P(at.Groups[1].Value) - sx / 2; s.Z0 = Num.P(at.Groups[2].Value) - sz / 2;
            }
            try
            {
                int w, h;
                ushort[] data = Png.LoadGray(System.IO.Path.Combine(dir, Str(hm, "file")), out w, out h);
                s.Map = s.Bake(data, w, h, low, high, trees, strokes, waters);
                s.Ground = data; s.GW = w; s.GH = h; s.GLow = low; s.GHigh = high;
                s.Mips = new Bitmap[] { s.Map, Half(s.Map), null };
                s.Mips[2] = Half(s.Mips[1]);
            }
            catch (Exception e) { s.Note = "imagem de altura nao lida: " + e.Message; }
        }
        else s.Note = "site has no height image";
        return s;
    }

    public void AddMachine(string name, double x, double z, double yaw)
    {
        Mach m = new Mach(); m.Name = name.Replace("delivered_", ""); m.X = x; m.Z = z; m.Yaw = yaw;
        Machines.Add(m);
    }

    static Bitmap Half(Bitmap src)
    {
        Bitmap d = new Bitmap(Math.Max(1, src.Width / 2), Math.Max(1, src.Height / 2), PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(d))
        using (ImageAttributes ia = new ImageAttributes())
        {
            ia.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(src, new Rectangle(0, 0, d.Width, d.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
        }
        return d;
    }

    public void FlipAll(RotateFlipType f) { foreach (Bitmap b in Mips) b.RotateFlip(f); }
    public void DisposeAll() { foreach (Bitmap b in Mips) b.Dispose(); }

    static void Disc(byte[] mask, int ow, int oh, double cx, double cy, double r, byte bit)
    {
        int x0 = Math.Max(0, (int)(cx - r)), x1 = Math.Min(ow - 1, (int)(cx + r) + 1);
        int y0 = Math.Max(0, (int)(cy - r)), y1 = Math.Min(oh - 1, (int)(cy + r) + 1);
        double r2 = r * r;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r2) mask[y * ow + x] |= bit;
    }

    // The base picture, in the style of the game's own site map: grass and woods, water,
    // pale steep ground, soft relief shading, brown contour lines with heavier index lines.
    Bitmap Bake(ushort[] src, int w, int h, double low, double high, List<PointF> trees, List<Stroke> strokes, List<double[]> waters)
    {
        int up = Math.Max(w, h) <= 1100 ? 2 : 1, step = 1;
        while (w / step > 2400 || h / step > 2400) step++;
        int ow = w * up / step, oh = h * up / step;
        double kx = ow / SX, kz = oh / SZ, mpx = SX / ow, mpz = SZ / oh, k = (high - low) / 65535.0;

        float[] el = new float[ow * oh];
        float emin = float.MaxValue, emax = float.MinValue;
        for (int y = 0; y < oh; y++)
        {
            double fy = Math.Max(0, Math.Min(h - 1, (y + 0.5) * h / oh - 0.5));
            int y0 = (int)fy, y1 = Math.Min(h - 1, y0 + 1); double ty = fy - y0;
            for (int x = 0; x < ow; x++)
            {
                double fx = Math.Max(0, Math.Min(w - 1, (x + 0.5) * w / ow - 0.5));
                int x0 = (int)fx, x1 = Math.Min(w - 1, x0 + 1); double tx = fx - x0;
                double a = src[y0 * w + x0] + (src[y0 * w + x1] - src[y0 * w + x0]) * tx;
                double b = src[y1 * w + x0] + (src[y1 * w + x1] - src[y1 * w + x0]) * tx;
                float e = (float)(low + (a + (b - a) * ty) * k);
                el[y * ow + x] = e;
                if (e < emin) emin = e; if (e > emax) emax = e;
            }
        }

        byte[] mask = new byte[ow * oh];
        foreach (PointF t in trees) Disc(mask, ow, oh, (t.X - X0) * kx, (t.Y - Z0) * kz, 3.3 * kx, WOODS);
        foreach (Stroke st in strokes)
            foreach (PointF p in st.Pts) Disc(mask, ow, oh, (p.X - X0) * kx, (p.Y - Z0) * kz, Math.Max(1.2, st.R * kx), st.Bit);
        foreach (double[] wl in waters)
        {
            double cx = (wl[0] - X0) * kx, cy = (wl[1] - Z0) * kz, r = wl[2] * kx;
            int x0 = Math.Max(0, (int)(cx - r)), x1 = Math.Min(ow - 1, (int)(cx + r) + 1);
            int y0 = Math.Max(0, (int)(cy - r)), y1 = Math.Min(oh - 1, (int)(cy + r) + 1);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r && el[y * ow + x] < wl[3]) mask[y * ow + x] |= WATER;
        }

        double relief = Math.Max(0.5, emax - emin);
        double ci = relief > 150 ? 10 : relief > 40 ? 5 : relief > 15 ? 2 : 1;
        int[] px = new int[ow * oh];
        for (int y = 0; y < oh; y++)
        {
            int yu = Math.Max(0, y - 1), yd = Math.Min(oh - 1, y + 1), yd2 = Math.Min(oh - 1, y + 2);
            for (int x = 0; x < ow; x++)
            {
                int xl = Math.Max(0, x - 1), xr = Math.Min(ow - 1, x + 1), xr2 = Math.Min(ow - 1, x + 2), i = y * ow + x;
                double e = el[i], er = el[y * ow + xr], ed = el[yd * ow + x];
                double gx = (er - el[y * ow + xl]) / ((xr - xl) * mpx + 1e-9), gz = (ed - el[yu * ow + x]) / ((yd - yu) * mpz + 1e-9);
                double shade = 1 + 0.85 * ((0.5 * gx + 0.7 + 0.5 * gz) / (Math.Sqrt(gx * gx + 1 + gz * gz) * 0.995) - 0.70);
                if (shade < 0.62) shade = 0.62; if (shade > 1.22) shade = 1.22;
                byte mk = mask[i];
                double r, g, b;
                if ((mk & WATER) != 0)
                {
                    bool edge = (mask[y * ow + xr2] & WATER) == 0 || (mask[yd2 * ow + x] & WATER) == 0
                             || (mask[y * ow + Math.Max(0, x - 2)] & WATER) == 0 || (mask[Math.Max(0, y - 2) * ow + x] & WATER) == 0;
                    if (edge) { r = 44; g = 98; b = 160; } else { r = 100; g = 174; b = 232; }
                }
                else
                {
                    if ((mk & TRACK) != 0) { r = 224; g = 202; b = 160; }
                    else if ((mk & ROCK) != 0) { r = 208; g = 202; b = 186; }
                    else if ((mk & WOODS) != 0) { r = 92; g = 152; b = 88; }
                    else { r = 178; g = 206; b = 130; }
                    double steep = (Math.Sqrt(gx * gx + gz * gz) - 0.55) / 0.6;
                    if (steep > 0) { if (steep > 1) steep = 1; steep *= 0.85; r += (240 - r) * steep; g += (232 - g) * steep; b += (206 - b) * steep; }
                    r *= shade; g *= shade; b *= shade;
                    int la = (int)Math.Floor(e / ci), lr = (int)Math.Floor(er / ci), ld = (int)Math.Floor(ed / ci);
                    bool line = la != lr || la != ld, index = false;
                    if (line) { int lv = Math.Max(la, Math.Max(lr, ld)); index = lv % 5 == 0; }
                    else
                    {
                        int lr2 = (int)Math.Floor(el[y * ow + xr2] / ci), ld2 = (int)Math.Floor(el[yd2 * ow + x] / ci);
                        if (la != lr2 && Math.Max(la, lr2) % 5 == 0) { line = true; index = true; }
                        else if (la != ld2 && Math.Max(la, ld2) % 5 == 0) { line = true; index = true; }
                    }
                    if (line)
                    {
                        double a = index ? 0.88 : 0.42;
                        r += (88 - r) * a; g += (58 - g) * a; b += (32 - b) * a;
                    }
                }
                int ri = r > 255 ? 255 : (int)r, gi = g > 255 ? 255 : (int)g, bi = b > 255 ? 255 : (int)b;
                px[i] = (255 << 24) | (ri << 16) | (gi << 8) | bi;
            }
        }
        Bitmap bmp = new Bitmap(ow, oh, PixelFormat.Format32bppPArgb);
        BitmapData bd = bmp.LockBits(new Rectangle(0, 0, ow, oh), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        Marshal.Copy(px, 0, bd.Scan0, px.Length);
        bmp.UnlockBits(bd);
        return bmp;
    }
}

// Reads the player's position from the running game, read-only. The game keeps one record per walker
// (the figure on foot) and per seat in use; each is found by two code addresses it starts with, which
// belong to one game build (0.2.0). When they are not found the overlay falls back to the log.
class MemTrack
{
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll")] static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
    [DllImport("kernel32.dll")] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI mbi, IntPtr len);
    [StructLayout(LayoutKind.Sequential)]
    struct MBI { public IntPtr Base, AllocBase; public uint AllocProtect; public IntPtr Size; public uint State, Protect, Type; }

    const long SigA = 0xECFD50, SigB = 0xED9200;   // the two code addresses a record starts with, from the game's base
    const int WalkerAt = 992, SeatAt = 384;         // where a record keeps the walker's and the seated machine's position

    class Rec
    {
        public long Addr; public double Wx, Wy, Wz, Sx, Sy, Sz;
        public double RefWx, RefWz, RefSx, RefSz, WalkSpeed, SeatSpeed; public long WalkMovedAt = -100000;
    }

    Process proc; IntPtr h = IntPtr.Zero; long modBase;
    List<Rec> recs = new List<Rec>(); long scanAt = -100000, refAt;
    Rec me, seat; readonly byte[] b24 = new byte[24];
    public bool Attached { get { return h != IntPtr.Zero && recs.Count > 0; } }

    void Detach() { if (h != IntPtr.Zero) CloseHandle(h); h = IntPtr.Zero; proc = null; recs.Clear(); me = null; seat = null; }

    bool Attach()
    {
        Process[] ps = Process.GetProcessesByName("dirttown");
        if (ps.Length == 0) return false;
        proc = ps[0];
        try { modBase = (long)proc.MainModule.BaseAddress; } catch { proc = null; return false; }
        h = OpenProcess(0x0410, false, proc.Id);
        return h != IntPtr.Zero;
    }

    void Scan()
    {
        long a = modBase + SigA, b = modBase + SigB;
        List<long> found = new List<long>();
        byte[] buf = new byte[8 << 20];
        long addr = 0x10000, max = 0x7FFFFFFF0000; MBI m; int mbiSize = Marshal.SizeOf(typeof(MBI));
        while (addr < max && VirtualQueryEx(h, (IntPtr)addr, out m, (IntPtr)mbiSize) != IntPtr.Zero)
        {
            long size = (long)m.Size, bs = (long)m.Base;
            if (m.State == 0x1000 && m.Protect == 0x04 && m.Type == 0x20000)
                for (long off = 0; off < size; off += buf.Length - 16)
                {
                    int want = (int)Math.Min(buf.Length, size - off); IntPtr got;
                    if (!ReadProcessMemory(h, (IntPtr)(bs + off), buf, (IntPtr)want, out got)) continue;
                    int n = (int)got - 15;
                    for (int i = 0; i < n; i += 8)
                        if (BitConverter.ToInt64(buf, i) == a && BitConverter.ToInt64(buf, i + 8) == b && found.Count < 512) found.Add(bs + off + i);
                }
            addr = bs + size;
        }
        List<Rec> next = new List<Rec>();
        foreach (long f in found)
        {
            Rec r = recs.Find(delegate(Rec o) { return o.Addr == f; });
            if (r == null) { r = new Rec(); r.Addr = f; Read(r); r.RefWx = r.Wx; r.RefWz = r.Wz; r.RefSx = r.Sx; r.RefSz = r.Sz; }
            next.Add(r);
        }
        recs = next;
        if (me != null && !recs.Contains(me)) me = null;
        if (seat != null && !recs.Contains(seat)) seat = null;
    }

    // Moves the walker. The only place this program writes to the game, and only when the user asks for it.
    // Returns null when done, else the reason it was not.
    public string Teleport(double x, double y, double z)
    {
        Rec r = me;
        if (h == IntPtr.Zero || proc == null || r == null) return "player not found in the game";
        if (seat != null) return "leave the machine first";
        if (r.WalkMovedAt < 0) return "walk a few steps first"; // until it moves there is no telling which walker is the player
        IntPtr hw = OpenProcess(0x0028, false, proc.Id); // write only
        if (hw == IntPtr.Zero) return "the game refused the write";
        byte[] v = new byte[24];
        Buffer.BlockCopy(BitConverter.GetBytes(x), 0, v, 0, 8); Buffer.BlockCopy(BitConverter.GetBytes(y), 0, v, 8, 8); Buffer.BlockCopy(BitConverter.GetBytes(z), 0, v, 16, 8);
        IntPtr n;
        bool ok = WriteProcessMemory(hw, (IntPtr)(r.Addr + WalkerAt), v, (IntPtr)24, out n);
        WriteProcessMemory(hw, (IntPtr)(r.Addr + WalkerAt + 128), v, (IntPtr)24, out n); // the walker's previous position
        CloseHandle(hw);
        return ok ? null : "the game refused the write";
    }

    // ---- filling a truck bed (optional, writes to the game) ----
    // The game's world record holds the list of materials at +0x31D8 (368 bytes each, name first) and the list
    // of containers at +0x16000 (832 bytes each: position at +0x60, cells at +0x128, 32 bytes a cell with four
    // layers: material ids in the bytes at +12, heights in metres in the floats at +16). Build 0.2.0.
    long world;
    readonly byte[] b8 = new byte[8];
    long Q(long addr) { IntPtr got; return ReadProcessMemory(h, (IntPtr)addr, b8, (IntPtr)8, out got) && (int)got == 8 ? BitConverter.ToInt64(b8, 0) : 0; }
    static bool Ptr(long v) { return v > 0x10000 && v < 0x7FFFFFFF0000; }
    bool MaterialsAt(long a, long b) { long n = b - a; return Ptr(a) && n > 0 && n % 0x170 == 0 && n / 0x170 <= 64; }
    bool WorldOk(long w)
    {
        if (w == 0) return false;
        long a = Q(w + 0x31D8), b = Q(w + 0x31E0), c = Q(w + 0x16000), d = Q(w + 0x16008);
        return MaterialsAt(a, b) && Q(a) == a + 0x10 && Ptr(c) && d >= c && (d - c) % 0x340 == 0 && (d - c) / 0x340 <= 4096;
    }
    long FindWorld()
    {
        byte[] buf = new byte[8 << 20];
        long addr = 0x10000, max = 0x7FFFFFFF0000; MBI m; int mbiSize = Marshal.SizeOf(typeof(MBI));
        while (addr < max && VirtualQueryEx(h, (IntPtr)addr, out m, (IntPtr)mbiSize) != IntPtr.Zero)
        {
            long size = (long)m.Size, bs = (long)m.Base;
            if (m.State == 0x1000 && m.Protect == 0x04 && m.Type == 0x20000)
                for (long off = 0; off < size; off += buf.Length - 16)
                {
                    int want = (int)Math.Min(buf.Length, size - off); IntPtr got;
                    if (!ReadProcessMemory(h, (IntPtr)(bs + off), buf, (IntPtr)want, out got)) continue;
                    int n = (int)got - 15;
                    for (int i = 0; i < n; i += 8)
                    {
                        long a = BitConverter.ToInt64(buf, i);
                        if (a < 0x10000 || a > 0x7FFFFFFF0000) continue;
                        long b = BitConverter.ToInt64(buf, i + 8), d = b - a;
                        if (d <= 0 || d > 64 * 0x170 || d % 0x170 != 0) continue;
                        long w = bs + off + i - 0x31D8;
                        if (WorldOk(w)) return w;
                    }
                }
            addr = bs + size;
        }
        return 0;
    }

    // Fills the bed nearest to (x, z) with one material. Returns what happened, in words.
    public string Fill(double x, double z, string material, double height)
    {
        if (h == IntPtr.Zero || proc == null) return "game not found";
        if (!WorldOk(world)) world = FindWorld();
        if (world == 0) return "could not find the game's containers (other game version?)";
        long ma = Q(world + 0x31D8), mb = Q(world + 0x31E0); int mat = -1; byte[] nb = new byte[32]; IntPtr got;
        for (int i = 0; i < (mb - ma) / 0x170 && i < 32; i++)
        {
            long sp = Q(ma + i * 0x170), sl = Q(ma + i * 0x170 + 8);
            if (sl <= 0 || sl > 31 || !ReadProcessMemory(h, (IntPtr)sp, nb, (IntPtr)sl, out got)) continue;
            if (System.Text.Encoding.ASCII.GetString(nb, 0, (int)sl) == material) { mat = i; break; }
        }
        if (mat < 0) return "this site has no material called " + material;
        long ca = Q(world + 0x16000), cb = Q(world + 0x16008), best = 0; double bestD = 15;
        for (long c = ca; c < cb; c += 0x340)
        {
            double cx, cy, cz;
            if (!Vec(c + 0x60, out cx, out cy, out cz)) continue;
            long ce = Q(c + 0x130) - Q(c + 0x128);
            if (ce <= 0 || ce > 32 * 100000) continue;
            double d = Math.Sqrt((cx - x) * (cx - x) + (cz - z) * (cz - z));
            if (d < bestD) { bestD = d; best = c; }
        }
        if (best == 0) return "no truck bed within 15 m";
        long cells = Q(best + 0x128); int count = (int)((Q(best + 0x130) - cells) / 32);
        byte[] data = new byte[count * 32];
        if (!ReadProcessMemory(h, (IntPtr)cells, data, (IntPtr)data.Length, out got) || (int)got != data.Length) return "could not read the bed";
        IntPtr hw = OpenProcess(0x0028, false, proc.Id);
        if (hw == IntPtr.Zero) return "the game refused the write";
        byte[] cell = new byte[20]; bool ok = true;
        for (int k = 0; k < count; k++)
        {
            // keep the flag bits of each id byte, set the first layer, clear the other three
            for (int j = 0; j < 4; j++) cell[j] = (byte)((data[k * 32 + 12 + j] & 0xE0) | (j == 0 ? mat : 0));
            Buffer.BlockCopy(BitConverter.GetBytes((float)height), 0, cell, 4, 4);
            Array.Clear(cell, 8, 12);
            ok &= WriteProcessMemory(hw, (IntPtr)(cells + k * 32 + 12), cell, (IntPtr)20, out got);
        }
        CloseHandle(hw);
        return ok ? "bed filled with " + material : "the game refused the write";
    }

    bool Vec(long addr, out double x, out double y, out double z)
    {
        IntPtr got; x = y = z = 0;
        if (!ReadProcessMemory(h, (IntPtr)addr, b24, (IntPtr)24, out got) || (int)got != 24) return false;
        x = BitConverter.ToDouble(b24, 0); y = BitConverter.ToDouble(b24, 8); z = BitConverter.ToDouble(b24, 16);
        return true;
    }

    bool Read(Rec r) { return Vec(r.Addr + WalkerAt, out r.Wx, out r.Wy, out r.Wz) && Vec(r.Addr + SeatAt, out r.Sx, out r.Sy, out r.Sz); }

    static bool Real(double x, double y, double z)
    {
        if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(z)) return false;
        if (Math.Abs(x) > 20000 || Math.Abs(z) > 20000 || Math.Abs(y) > 5000) return false;
        return Math.Abs(x) + Math.Abs(z) > 1.5;   // unused records sit at the origin
    }

    public bool Step(long now, out double x, out double y, out double z, out string src)
    {
        x = y = z = 0; src = null;
        if (h == IntPtr.Zero) { if (!Attach()) return false; scanAt = -100000; }
        try { if (proc.HasExited) { Detach(); return false; } } catch { Detach(); return false; }
        if (now - scanAt > (recs.Count == 0 || me == null ? 8000 : 30000)) { scanAt = now; Scan(); }
        if (recs.Count == 0) return false;

        bool slow = now - refAt >= 400; double dt = (now - refAt) / 1000.0;
        foreach (Rec r in recs)
        {
            if (!Read(r)) { r.Wx = r.Wz = r.Sx = r.Sz = 0; continue; }
            if (slow)
            {
                r.WalkSpeed = Math.Sqrt((r.Wx - r.RefWx) * (r.Wx - r.RefWx) + (r.Wz - r.RefWz) * (r.Wz - r.RefWz)) / dt;
                r.SeatSpeed = Math.Sqrt((r.Sx - r.RefSx) * (r.Sx - r.RefSx) + (r.Sz - r.RefSz) * (r.Sz - r.RefSz)) / dt;
                r.RefWx = r.Wx; r.RefWz = r.Wz; r.RefSx = r.Sx; r.RefSz = r.Sz;
                if (r.WalkSpeed > 0.3 && r.WalkSpeed < 200) r.WalkMovedAt = now;
            }
        }
        if (slow) refAt = now;

        // the player's walker: a real position that no other walker shares (unused ones all stand on the start),
        // and among those the one that moved last
        if (slow || me == null)
        {
            Rec best = null;
            foreach (Rec r in recs)
            {
                if (!Real(r.Wx, r.Wy, r.Wz)) continue;
                bool shared = false;
                foreach (Rec o in recs) if (o != r && Math.Abs(o.Wx - r.Wx) < 0.01 && Math.Abs(o.Wz - r.Wz) < 0.01) { shared = true; break; }
                if (shared) continue;
                if (best == null || r.WalkMovedAt > best.WalkMovedAt) best = r;
            }
            if (best != null && (me == null || !Real(me.Wx, me.Wy, me.Wz) || best.WalkMovedAt > me.WalkMovedAt + 1500)) me = best;
        }
        if (me == null)
        {
            // nobody has left the start yet: the start is where the player stands
            foreach (Rec r in recs) if (Real(r.Wx, r.Wy, r.Wz)) { x = r.Wx; y = r.Wy; z = r.Wz; src = "on foot"; return true; }
            return false;
        }

        // seated: the walker stays where it boarded, and the machine's own record starts to move near it
        if (slow)
        {
            if (me.WalkSpeed > 0.3) seat = null;
            else if (seat == null || !Real(seat.Sx, seat.Sy, seat.Sz))
            {
                seat = null; double bestD = 30;
                foreach (Rec r in recs)
                {
                    if (!Real(r.Sx, r.Sy, r.Sz) || r.SeatSpeed < 0.5 || r.SeatSpeed > 200) continue;
                    double d = Math.Sqrt((r.Sx - me.Wx) * (r.Sx - me.Wx) + (r.Sz - me.Wz) * (r.Sz - me.Wz));
                    if (d < bestD) { bestD = d; seat = r; }
                }
            }
        }
        if (seat != null) { x = seat.Sx; y = seat.Sy; z = seat.Sz; src = "in a machine"; return true; }
        x = me.Wx; y = me.Wy; z = me.Wz; src = "on foot";
        return true;
    }
}

class Overlay : Form
{
    // ---- Win32 ----
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    bool mPoll; long mToggleAt = -100000;
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point p);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    static readonly Color Paper = Color.FromArgb(236, 220, 170), Ink = Color.FromArgb(60, 42, 26), JobRed = Color.FromArgb(196, 44, 40);

    // ---- settings ----
    readonly string logPath, iniPath;
    readonly List<string> siteDirs = new List<string>();
    readonly bool always;
    readonly Dictionary<string, string> ini = new Dictionary<string, string>();
    int miniSize = 320, marginX = 16, marginY = 16;

    // ---- log state ----
    long logOffset; string logRest = "";
    Dictionary<string, string> siteIndex;
    static readonly Regex reSite = new Regex(@"^site '(.+)' loaded in ");
    static readonly Regex rePos = new Regex(@"^mod ([^:]+): print: MMPOS " + Num.F + " " + Num.F + " " + Num.F + " " + Num.F + " " + Num.F);
    static readonly Regex reSpawn = new Regex(@"^spawn: (\S+) at \(" + Num.F + ", " + Num.F + @"\) yaw " + Num.F);
    static readonly Regex reDone = new Regex(@"^mission: task (\d+), .*\bdone by ");

    // ---- map state ----
    SiteMap site;
    bool flipX, flipZ, showRes = true, teleport, fill, filling; string fillMaterial = "gravel"; double fillHeight = 1.2;
 string tpMsg = ""; long tpMsgAt = -100000;
    long memAt = -100000, logHeadAt = -100000, logPosAt = -100000; bool hasMem, memSeated; long memMovedAt = -100000; double memX, memZ;
    readonly Dictionary<string, double[]> modLast = new Dictionary<string, double[]>(); // per tracked mod: x, z, when it last moved
    double headRefX, headRefZ; Thread memThread;
    bool hasPos; double tx, tz, velX, velZ, px, pz, height, hx, hz = -1; string posMod = "";
    volatile bool tailing; Thread tailThread; long statLate, statAt; int statPos, statTicks, statPaints;
    readonly Stopwatch clock = Stopwatch.StartNew(); readonly MemTrack mem = new MemTrack(); long posAt = -100000;
    readonly List<PointF> trail = new List<PointF>();
    readonly List<long> trailAt = new List<long>(); // when each trail point was added
    const int TrailMs = 15000;
    bool big, follow = true, dragging, dirty = true, wasStale, fine; long changedAt; Point dragAt;
    double bigCx, bigCy, bigZoom = 2, miniZoom = 2;
    bool hasWp; double wpX, wpZ;
    Mission selected; int panelScroll;
    readonly List<KeyValuePair<Rectangle, Mission>> panelRows = new List<KeyValuePair<Rectangle, Mission>>();
    const int PanelW = 360;

    // ---- window state ----
    IntPtr hook, gameWnd, lastFg; bool lastFgGame; HookProc hookFn; bool mDown;
    Rectangle gameRect;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    NotifyIcon tray; int tick; readonly int ownPid = Process.GetCurrentProcess().Id;
    readonly Font fSmall = new Font("Segoe UI", 9f), fBold = new Font("Segoe UI", 9.5f, FontStyle.Bold), fBig = new Font("Segoe UI Semibold", 13f), fGrid = new Font("Segoe UI", 7.5f, FontStyle.Bold);
    readonly FontFamily labelFamily = new FontFamily("Segoe UI");

    public Overlay(string log, List<string> extraDirs, bool alwaysShow)
    {
        logPath = log; always = alwaysShow;
        iniPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "minimap.ini");
        LoadIni();
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dirt Town");
        siteDirs.AddRange(extraDirs);
        if (Directory.Exists(root))
            foreach (string acct in Directory.GetDirectories(root))
            {
                siteDirs.Add(Path.Combine(acct, "workshop"));
                siteDirs.Add(Path.Combine(acct, "sites"));
            }
        foreach (Process p in Process.GetProcessesByName("dirttown"))
            try
            {
                string steamapps = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(p.MainModule.FileName)));
                siteDirs.Add(Path.Combine(steamapps, @"workshop\content\5275590"));
            }
            catch { }

        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        StartPosition = FormStartPosition.Manual; BackColor = Paper;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        gameRect = Screen.PrimaryScreen.Bounds;
        Bounds = new Rectangle(gameRect.Left + marginX, gameRect.Top + marginY, miniSize, miniSize);
        Opacity = 0;
        timer.Interval = 16; timer.Tick += delegate { OnTick(); };
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE; return cp; }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        hookFn = KeyHook;
        hook = SetWindowsHookEx(13, hookFn, GetModuleHandle(null), 0);
        tray = new NotifyIcon();
        tray.Icon = SystemIcons.Application; tray.Text = "Dirt Town minimap"; tray.Visible = true;
        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add("Quit", null, delegate { Close(); });
        tray.ContextMenuStrip = menu;
        ReadLog();
        tailing = true;
        tailThread = new Thread(TailLoop); tailThread.IsBackground = true; tailThread.Start();
        memThread = new Thread(MemLoop); memThread.IsBackground = true; memThread.Start();
        timer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        tailing = false;
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        if (tray != null) tray.Visible = false;
        SaveIni();
        base.OnFormClosed(e);
    }

    // ---- settings file ----
    void LoadIni()
    {
        if (File.Exists(iniPath))
            foreach (string line in File.ReadAllLines(iniPath))
            {
                int i = line.IndexOf('=');
                if (i > 0) ini[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
        string v; double d; int n;
        if (ini.TryGetValue("mini_size", out v) && int.TryParse(v, out n)) miniSize = Math.Max(120, n);
        if (ini.TryGetValue("margin_x", out v) && int.TryParse(v, out n)) marginX = n;
        if (ini.TryGetValue("margin_y", out v) && int.TryParse(v, out n)) marginY = n;
        if (ini.TryGetValue("fill", out v)) fill = v == "on" || v == "1" || v == "true";
        if (ini.TryGetValue("fill_material", out v) && v.Length > 0) fillMaterial = v;
        if (ini.TryGetValue("fill_height", out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) fillHeight = Math.Max(0, Math.Min(3, d));
        if (ini.TryGetValue("teleport", out v)) teleport = v == "on" || v == "1" || v == "true";
        if (ini.TryGetValue("mini_zoom", out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) miniZoom = d;
    }

    void SaveIni()
    {
        ini["mini_size"] = miniSize.ToString(); ini["margin_x"] = marginX.ToString(); ini["margin_y"] = marginY.ToString();
        ini["mini_zoom"] = miniZoom.ToString("0.###", CultureInfo.InvariantCulture);
        if (site != null) ini["flip:" + site.Name] = (flipX ? "x" : "") + (flipZ ? "z" : "");
        List<string> lines = new List<string>();
        foreach (KeyValuePair<string, string> kv in ini) lines.Add(kv.Key + "=" + kv.Value);
        try { File.WriteAllLines(iniPath, lines.ToArray()); } catch { }
    }

    // ---- game log ----
    public void ReadLog()
    {
        try
        {
            using (FileStream fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length < logOffset) { logOffset = 0; logRest = ""; } // a new run started
                if (fs.Length == logOffset) return;
                fs.Seek(logOffset, SeekOrigin.Begin);
                byte[] buf = new byte[fs.Length - logOffset];
                int n = fs.Read(buf, 0, buf.Length);
                logOffset += n;
                string text = logRest + Encoding.UTF8.GetString(buf, 0, n);
                int last = text.LastIndexOf('\n');
                logRest = last < 0 ? text : text.Substring(last + 1);
                if (last < 0) return;
                string[] lines = text.Substring(0, last).Split('\n');
                long stamp = clock.ElapsedMilliseconds;
                if (tailing) BeginInvoke((MethodInvoker)delegate { Feed(lines, stamp); });
                else Feed(lines, stamp);
            }
        }
        catch (IOException) { }
    }

    void Feed(string[] lines, long stamp)
    {
        long late = clock.ElapsedMilliseconds - stamp;
        if (late > statLate) statLate = late;
        foreach (string raw in lines) OnLine(raw.TrimEnd('\r'), stamp);
    }

    // the player's position read straight from the game (on foot and in any machine), about 20 times a second
    void MemLoop()
    {
        MemTrack mt = mem;
        while (tailing)
        {
            long now = clock.ElapsedMilliseconds;
            double x = 0, y = 0, z = 0; string src = null; bool ok = false;
            try { ok = mt.Step(now, out x, out y, out z, out src); } catch { }
            if (ok)
            {
                double fx = x, fy = y, fz = z; string fs = src; long at = now;
                try { BeginInvoke((MethodInvoker)delegate { FromMemory(fx, fy, fz, fs, at); }); } catch { }
            }
            Thread.Sleep(mt.Attached ? 50 : 1000);
        }
    }

    void FromMemory(double x, double y, double z, string src, long now)
    {
        if (!hasMem || Math.Abs(x - memX) + Math.Abs(z - memZ) > 0.03) memMovedAt = now;
        memAt = now; hasMem = true; memX = x; memZ = z; memSeated = src == "in a machine";
        if (site == null) return;
        // a tracked machine that reported a moment ago is being driven: its own reading is the exact one,
        // unless the player's reading is moving somewhere else
        if (now - logPosAt < 700 && (now - memMovedAt > 1200 || Math.Abs(x - tx) + Math.Abs(z - tz) < 15)) return;
        // heading from the direction of travel, unless a tracked machine has just reported its own
        double dx = x - headRefX, dz = z - headRefZ, d = Math.Sqrt(dx * dx + dz * dz);
        if (d > 30) { headRefX = x; headRefZ = z; }
        else if (d > 0.6) { if (now - logHeadAt > 600) { hx = dx / d; hz = dz / d; } headRefX = x; headRefZ = z; }
        SetPos(x, y, z, src, now);
        dirty = true;
    }

    // the log is followed on its own thread, so a busy window never delays a position
    void TailLoop()
    {
        while (tailing)
        {
            try { ReadLog(); } catch { }
            Thread.Sleep(8);
        }
    }

    void OnLine(string line, long now)
    {
        if (line.Length < 8) return;
        char c = line[0];
        if (c == 's' && line.StartsWith("site '"))
        {
            Match m = reSite.Match(line);
            if (m.Success) SetSite(m.Groups[1].Value);
        }
        else if (c == 'm' && line.StartsWith("mod ") && line.IndexOf("MMPOS", StringComparison.Ordinal) > 0)
        {
            Match m = rePos.Match(line);
            if (!m.Success) return;
            // Several machines can report at once: some mods cannot tell whether anyone is seated, so a parked
            // one keeps reporting. Only the machine the player is in counts.
            string mod = m.Groups[1].Value;
            double rx = Num.P(m.Groups[2].Value), ry = Num.P(m.Groups[3].Value), rz = Num.P(m.Groups[4].Value);
            double[] last; bool moving = false;
            if (modLast.TryGetValue(mod, out last)) moving = Math.Abs(last[0] - rx) + Math.Abs(last[1] - rz) > 0.03;
            modLast[mod] = new double[] { rx, rz, moving ? now : (last != null ? last[2] : -100000), now };
            bool movedLately = now - modLast[mod][2] < 1500, mem = hasMem && now - memAt < 1500;
            double fx = Num.P(m.Groups[5].Value), fz = Num.P(m.Groups[6].Value);
            bool memMoving = mem && now - memMovedAt < 1200, nearMem = mem && Math.Abs(rx - memX) + Math.Abs(rz - memZ) < 15;
            // The memory reading does not see every machine, so a tracked machine that is moving while the
            // player's own reading stands still is the one being driven. One that sits still only counts if it
            // is already the one shown and the player has not walked off since.
            if (memMoving && !nearMem) return;
            if (!movedLately && !nearMem && (mod != posMod || memMovedAt > logPosAt)) return;
            foreach (KeyValuePair<string, double[]> o in modLast)
            {
                if (o.Key == mod || now - o.Value[3] > 800) continue;          // only machines reporting right now compete
                bool otherMoved = now - o.Value[2] < 1500;
                if (otherMoved && !movedLately) return;                         // the other one is being driven, this one is parked
                if (otherMoved == movedLately && o.Key == posMod) return;       // no way to tell them apart: keep the one shown
            }
            if (fx * fx + fz * fz > 0.01) { hx = fx; hz = fz; logHeadAt = now; }
            logPosAt = now;
            SetPos(rx, ry, rz, mod, now);
        }
        else OnLine2(line, now, c);
    }

    void SetPos(double nx, double ny, double nz, string src, long now)
    {
            posMod = src; height = ny;
            double since = (now - posAt) / 1000.0;
            // speed between the last two readings, used to run ahead until the next one
            bool jump = !hasPos || since > 1.5 || since < 0.02 || Math.Abs(nx - tx) + Math.Abs(nz - tz) > 25;
            if (jump) { velX = 0; velZ = 0; if (!hasPos || since > 1.5) { px = nx; pz = nz; } }
            else { velX = (nx - tx) / since; velZ = (nz - tz) / since; }
            tx = nx; tz = nz; posAt = now; statPos++;
            hasPos = true;
            if (trail.Count == 0 || Dist(trail[trail.Count - 1], tx, tz) > 1.5)
            {
                trail.Add(new PointF((float)tx, (float)tz)); trailAt.Add(now);
            }
    }

    void OnLine2(string line, long now, char c)
    {
        if (site != null && c == 's' && line.StartsWith("spawn: "))
        {
            Match m = reSpawn.Match(line);
            if (m.Success) { site.AddMachine(m.Groups[1].Value, Num.P(m.Groups[2].Value), Num.P(m.Groups[3].Value), Num.P(m.Groups[4].Value)); dirty = true; }
        }
        else if (site != null && c == 'm' && line.StartsWith("mission: task "))
        {
            Match m = reDone.Match(line);
            if (!m.Success) return;
            int id = int.Parse(m.Groups[1].Value);
            foreach (Job j in site.Jobs) if (j.Id == id) j.Done = true;
            dirty = true;
        }
    }

    // the shown position: the last reading carried forward at its speed, eased so corrections do not jerk
    void Step()
    {
        if (!hasPos) return;
        double age = Math.Min(0.3, (clock.ElapsedMilliseconds - posAt) / 1000.0);
        double gx = tx + velX * age, gz = tz + velZ * age;
        px += (gx - px) * 0.45; pz += (gz - pz) * 0.45;
    }

    static double Dist(PointF a, double x, double z) { return Math.Sqrt((a.X - x) * (a.X - x) + (a.Y - z) * (a.Y - z)); }

    void BuildIndex()
    {
        siteIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in siteDirs)
        {
            if (!Directory.Exists(dir)) continue;
            string[] files;
            try { files = Directory.GetFiles(dir, "*.toml", SearchOption.AllDirectories); } catch { continue; }
            foreach (string f in files)
            {
                string fn = Path.GetFileName(f).ToLowerInvariant();
                if (fn == "workshop.toml" || fn == "mod.toml" || fn.EndsWith(".walk.toml")) continue;
                try
                {
                    string head;
                    using (StreamReader r = new StreamReader(f)) { char[] c = new char[8192]; head = new string(c, 0, r.Read(c, 0, c.Length)); }
                    Match m = Regex.Match(head, "(?m)^name\\s*=\\s*\"([^\"]*)\"");
                    if (m.Success && head.IndexOf("[[item]]", StringComparison.Ordinal) < 0 && !siteIndex.ContainsKey(m.Groups[1].Value))
                        siteIndex[m.Groups[1].Value] = f;
                }
                catch { }
            }
        }
    }

    void SetSite(string name)
    {
        if (site != null) ini["flip:" + site.Name] = (flipX ? "x" : "") + (flipZ ? "z" : "");
        trail.Clear(); trailAt.Clear(); hasPos = false; hasWp = false; follow = true; selected = null; panelScroll = 0; dirty = true;
        if (site != null) site.DisposeAll();
        if (name == "start") { site = null; return; } // the main menu's backdrop
        string path;
        if (siteIndex == null || !siteIndex.ContainsKey(name)) BuildIndex();
        siteIndex.TryGetValue(name, out path);
        try { site = SiteMap.Load(name, path); }
        catch (Exception e) { site = SiteMap.Load(name, null); site.Note = "arquivo do site nao lido: " + e.Message; }
        string f; ini.TryGetValue("flip:" + name, out f);
        flipX = f != null && f.Contains("x"); flipZ = f != null && f.Contains("z");
        if (flipX) site.FlipAll(RotateFlipType.RotateNoneFlipX);
        if (flipZ) site.FlipAll(RotateFlipType.RotateNoneFlipY);
        bigCx = site.SX / 2; bigCy = site.SZ / 2;
    }

    void Flip(bool x)
    {
        if (site == null) return;
        if (x) flipX = !flipX; else flipZ = !flipZ;
        site.FlipAll(x ? RotateFlipType.RotateNoneFlipX : RotateFlipType.RotateNoneFlipY);
        if (x) bigCx = site.SX - bigCx; else bigCy = site.SZ - bigCy;
        SaveIni();
    }

    // world (x, z) -> map metres, in the orientation the picture is shown
    void W2M(double x, double z, out double mx, out double my)
    {
        mx = x - site.X0; my = z - site.Z0;
        if (flipX) mx = site.SX - mx;
        if (flipZ) my = site.SZ - my;
    }

    // ---- window behaviour ----
    bool IsGame(IntPtr h)
    {
        if (h == lastFg) return lastFgGame;
        lastFg = h; lastFgGame = false;
        if (h == IntPtr.Zero) return false;
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (pid == ownPid) return false;
        try { lastFgGame = Process.GetProcessById((int)pid).ProcessName.Equals("dirttown", StringComparison.OrdinalIgnoreCase); }
        catch { }
        return lastFgGame;
    }

    IntPtr KeyHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Marshal.ReadInt32(lParam) == 0x4D) // M
        {
            int msg = wParam.ToInt32();
            if (msg == 0x101) mDown = false;
            else if (msg == 0x100 && !mDown)
            {
                mDown = true;
                IntPtr fg = GetForegroundWindow();
                if ((always || fg == Handle || IsGame(fg)) && clock.ElapsedMilliseconds - mToggleAt > 300)
                {
                    mToggleAt = clock.ElapsedMilliseconds;
                    BeginInvoke((MethodInvoker)delegate { SetBig(!big, true); });
                }
            }
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    void SetBig(bool on, bool refocus)
    {
        if (big == on) return;
        big = on; dragging = false; dirty = true;
        Opacity = on ? 1.0 : 0.92; // fully opaque is not a layered window, which paints much faster
        int ex = GetWindowLong(Handle, GWL_EXSTYLE);
        ex = on ? ex & ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE) : ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        SetWindowLong(Handle, GWL_EXSTYLE, ex);
        PlaceWindow();
        if (on)
        {
            follow = false;
            if (site != null)
            {
                bigZoom = Math.Max(0.2, Math.Min((Width - PanelW) / site.SX, Height / site.SZ) * 0.96);
                bigCx = site.SX / 2 + PanelW / 2.0 / bigZoom; bigCy = site.SZ / 2;
            }
            uint pid, me = GetCurrentThreadId(), other = GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            AttachThreadInput(me, other, true);
            SetForegroundWindow(Handle);
            AttachThreadInput(me, other, false);
            Activate();
        }
        else if (refocus && gameWnd != IntPtr.Zero) SetForegroundWindow(gameWnd);
    }

    void PlaceWindow()
    {
        Rectangle r = gameRect, want;
        if (big) want = new Rectangle(r.Left + r.Width / 16, r.Top + r.Height / 16, r.Width * 14 / 16, r.Height * 14 / 16);
        else want = new Rectangle(r.Left + marginX, r.Top + marginY, miniSize, miniSize);
        if (Bounds != want) { Bounds = want; dirty = true; }
    }

    void OnTick()
    {
        tick++; statTicks++;
        // Windows drops a keyboard hook that ever answers late, so the M key is also watched here
        bool mNow = (GetAsyncKeyState(0x4D) & 0x8000) != 0;
        if (mNow && !mPoll && clock.ElapsedMilliseconds - mToggleAt > 300)
        {
            IntPtr fg = GetForegroundWindow();
            if (always || fg == Handle || IsGame(fg)) { mToggleAt = clock.ElapsedMilliseconds; SetBig(!big, true); }
        }
        mPoll = mNow;
        if (clock.ElapsedMilliseconds - statAt >= 2000)
        {
            double sec = (clock.ElapsedMilliseconds - statAt) / 1000.0;
            try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "minimap_stats.txt"), string.Format(CultureInfo.InvariantCulture,
                "per second: {0:0} ticks, {1:0} paints, {2:0.0} positions; worst delay from log to window {3} ms; visible {4}; source {5}; x {6:0.0} z {7:0.0}\r\n",
                statTicks / sec, statPaints / sec, statPos / sec, statLate, Opacity > 0, posMod, tx, tz)); } catch { }
            statAt = clock.ElapsedMilliseconds; statTicks = 0; statPaints = 0; statPos = 0; statLate = 0;
        }
        if (tick % 8 == 0)
        {
            IntPtr fg = GetForegroundWindow();
            bool game = IsGame(fg), self = fg == Handle;
            if (game)
            {
                gameWnd = fg;
                RECT c; Point o = new Point(0, 0);
                if (GetClientRect(fg, out c) && ClientToScreen(fg, ref o) && c.R > 200) gameRect = new Rectangle(o.X, o.Y, c.R, c.B);
            }
            if (big && !game && !self && !always) SetBig(false, false);
            PlaceWindow();
            double want = (always || game || (big && self)) ? (big ? 1.0 : 0.92) : 0;
            if (Math.Abs(Opacity - want) > 0.001) { Opacity = want; dirty = true; }
        }
        // the trail keeps only the last seconds, and its fading needs a repaint now and then
        long trailNow = clock.ElapsedMilliseconds;
        while (trailAt.Count > 0 && trailNow - trailAt[0] > TrailMs) { trailAt.RemoveAt(0); trail.RemoveAt(0); dirty = true; }
        if (trail.Count > 0 && tick % 12 == 0) dirty = true;
        if (Opacity <= 0) return;
        double ox = px, oz = pz;
        Step();
        bool stale = hasPos && clock.ElapsedMilliseconds - posAt > 3000;
        double zoom = big ? bigZoom : miniZoom;
        if (Math.Abs(px - ox) * zoom > 0.2 || Math.Abs(pz - oz) * zoom > 0.2 || stale != wasStale) dirty = true;
        wasStale = stale;
        long nowMs = clock.ElapsedMilliseconds;
        if (dirty) { dirty = false; fine = false; changedAt = nowMs; Invalidate(); }
    }

    // ---- input on the big map ----
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!big) return;
        double pan = 80 / bigZoom;
        switch (e.KeyCode)
        {
            case Keys.Escape: SetBig(false, true); break;
            case Keys.Add: case Keys.Oemplus: ZoomAt(1.25, (Width - PanelW) / 2, Height / 2); break;
            case Keys.Subtract: case Keys.OemMinus: ZoomAt(0.8, (Width - PanelW) / 2, Height / 2); break;
            case Keys.Left: follow = false; bigCx -= pan; break;
            case Keys.Right: follow = false; bigCx += pan; break;
            case Keys.Up: follow = false; bigCy -= pan; break;
            case Keys.Down: follow = false; bigCy += pan; break;
            case Keys.F: case Keys.Space: follow = true; break;
            case Keys.H: Flip(true); break;
            case Keys.R: showRes = !showRes; break;
            case Keys.G:
                if (fill && hasPos && !filling)
                {
                    // the first use searches the game's memory, which takes a few seconds: not on the window's thread
                    filling = true; tpMsg = "filling the bed..."; tpMsgAt = clock.ElapsedMilliseconds; dirty = true;
                    double fx = px, fz = pz;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        string r; try { r = mem.Fill(fx, fz, fillMaterial, fillHeight); } catch (Exception ex) { r = "fill failed: " + ex.Message; }
                        tpMsg = r; tpMsgAt = clock.ElapsedMilliseconds; filling = false; dirty = true;
                    });
                }
                break;
            case Keys.V: Flip(false); break;
            case Keys.C: trail.Clear(); trailAt.Clear(); break;
            case Keys.Delete: hasWp = false; selected = null; break;
            case Keys.OemOpenBrackets: miniZoom = Math.Max(0.25, miniZoom / 1.25); SaveIni(); break;
            case Keys.OemCloseBrackets: miniZoom = Math.Min(12, miniZoom * 1.25); SaveIni(); break;
        }
        dirty = true;
    }

    void ZoomAt(double f, int sx, int sy)
    {
        double z = Math.Max(0.1, Math.Min(40, bigZoom * f));
        if (follow && hasPos) { bigZoom = z; return; }
        double mx = bigCx + (sx - Width / 2.0) / bigZoom, my = bigCy + (sy - Height / 2.0) / bigZoom;
        bigZoom = z;
        bigCx = mx - (sx - Width / 2.0) / z; bigCy = my - (sy - Height / 2.0) / z;
    }

    bool InPanel(Point p) { return site != null && site.Missions.Count > 0 && p.X >= Width - PanelW; }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!big) return;
        if (InPanel(e.Location)) panelScroll = Math.Max(0, panelScroll - Math.Sign(e.Delta) * 60);
        else { follow = false; ZoomAt(e.Delta > 0 ? 1.2 : 1 / 1.2, e.X, e.Y); }
        dirty = true;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (!big || site == null) return;
        dirty = true;
        if (InPanel(e.Location))
        {
            foreach (KeyValuePair<Rectangle, Mission> row in panelRows)
                if (row.Key.Contains(e.Location))
                {
                    selected = selected == row.Value ? null : row.Value;
                    if (selected != null && selected.HasPos)
                    {
                        hasWp = true; wpX = selected.X; wpZ = selected.Z; follow = false;
                        double mx, my; W2M(wpX, wpZ, out mx, out my);
                        if (bigZoom < 1.6) bigZoom = 1.6;
                        bigCx = mx + PanelW / 2.0 / bigZoom; bigCy = my;
                    }
                    break;
                }
            return;
        }
        if (e.Button == MouseButtons.Left && teleport && (ModifierKeys & Keys.Control) != 0)
        {
            double mx = bigCx + (e.X - Width / 2.0) / bigZoom, my = bigCy + (e.Y - Height / 2.0) / bigZoom;
            double wx = site.X0 + (flipX ? site.SX - mx : mx), wz = site.Z0 + (flipZ ? site.SZ - my : my), wy;
            string why;
            if (posMod != "on foot" || clock.ElapsedMilliseconds - memAt > 1500) why = "only on foot";
            else if (!site.HeightAt(wx, wz, out wy)) why = "outside the site";
            else why = mem.Teleport(wx, wy + 1.5, wz);
            tpMsg = why == null ? "teleported to " + CellName(wx, wz) : "teleport: " + why; tpMsgAt = clock.ElapsedMilliseconds;
        }
        else if (e.Button == MouseButtons.Left) { dragging = true; dragAt = e.Location; follow = false; }
        else if (e.Button == MouseButtons.Right)
        {
            double mx = bigCx + (e.X - Width / 2.0) / bigZoom, my = bigCy + (e.Y - Height / 2.0) / bigZoom;
            double wx = site.X0 + (flipX ? site.SX - mx : mx), wz = site.Z0 + (flipZ ? site.SZ - my : my);
            if (hasWp && Math.Sqrt((wx - wpX) * (wx - wpX) + (wz - wpZ) * (wz - wpZ)) * bigZoom < 14) hasWp = false;
            else { hasWp = true; wpX = wx; wpZ = wz; }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!dragging) return;
        bigCx -= (e.X - dragAt.X) / bigZoom; bigCy -= (e.Y - dragAt.Y) / bigZoom;
        dragAt = e.Location; fine = false; changedAt = clock.ElapsedMilliseconds; Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e) { if (dragging) { dragging = false; dirty = true; } }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { if (big && !InPanel(e.Location)) { follow = true; dirty = true; } }

    // ---- drawing ----
    protected override void OnPaint(PaintEventArgs e) { statPaints++; Draw(e.Graphics, ClientSize.Width, ClientSize.Height, big); }

    public void Draw(Graphics g, int w, int h, bool bigView)
    {
        g.Clear(Paper);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        if (site == null)
        {
            using (Brush b = new SolidBrush(Ink)) g.DrawString("Dirt Town minimap\nwaiting for a site to load", fSmall, b, 10, 10);
            Frame(g, w, h);
            return;
        }
        double zoom = bigView ? bigZoom : miniZoom, cx, cy, pmx = 0, pmy = 0;
        if (hasPos) W2M(px, pz, out pmx, out pmy);
        bool panel = bigView && site.Missions.Count > 0;
        if (bigView)
        {
            if (follow && hasPos) { bigCx = pmx + (panel ? PanelW / 2.0 / zoom : 0); bigCy = pmy; }
            cx = bigCx; cy = bigCy;
        }
        else if (hasPos) { cx = pmx; cy = pmy; }
        else if (site.HasSpawn) W2M(site.SpawnX, site.SpawnZ, out cx, out cy);
        else { cx = site.SX / 2; cy = site.SZ / 2; }
        double ox = w / 2.0 - cx * zoom, oy = h / 2.0 - cy * zoom; // screen = map * zoom + o

        if (site.Map != null)
        {
            double a0 = Math.Max(0, -ox / zoom), b0 = Math.Max(0, -oy / zoom);
            double a1 = Math.Min(site.SX, (w - ox) / zoom), b1 = Math.Min(site.SZ, (h - oy) / zoom);
            if (a1 > a0 && b1 > b0)
            {
                // the copy closest to one picture pixel per screen pixel, so the fast filter still looks clean
                int level = 0;
                while (level < site.Mips.Length - 1 && site.Mips[level].Width / site.SX / zoom > 1.5) level++;
                Bitmap map = site.Mips[level];
                double kx = map.Width / site.SX, ky = map.Height / site.SZ;
                g.SmoothingMode = SmoothingMode.None;
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = (!bigView || fine) ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(map,
                    new RectangleF((float)(a0 * zoom + ox), (float)(b0 * zoom + oy), (float)((a1 - a0) * zoom), (float)((b1 - b0) * zoom)),
                    new RectangleF((float)(a0 * kx), (float)(b0 * ky), (float)((a1 - a0) * kx), (float)((b1 - b0) * ky)), GraphicsUnit.Pixel);
                g.PixelOffsetMode = PixelOffsetMode.Default;
                g.CompositingMode = CompositingMode.SourceOver;
            }
        }
        else
        {
            double gs = 50;
            using (Pen gp = new Pen(Color.FromArgb(40, Ink), 1))
            {
                for (double m = Math.Ceiling(-ox / zoom / gs) * gs; m * zoom + ox < w; m += gs) g.DrawLine(gp, (float)(m * zoom + ox), 0, (float)(m * zoom + ox), h);
                for (double m = Math.Ceiling(-oy / zoom / gs) * gs; m * zoom + oy < h; m += gs) g.DrawLine(gp, 0, (float)(m * zoom + oy), w, (float)(m * zoom + oy));
            }
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (Pen edge = new Pen(Ink, 2)) g.DrawRectangle(edge, (float)ox, (float)oy, (float)(site.SX * zoom), (float)(site.SZ * zoom));

        DrawGrid(g, w, h, zoom, ox, oy);
        if (showRes) DrawResources(g, w, h, zoom, ox, oy, bigView);

        // roads
        foreach (Road r in site.Roads)
        {
            PointF[] pts = new PointF[r.Pts.Count];
            for (int i = 0; i < pts.Length; i++) pts[i] = S(r.Pts[i].X, r.Pts[i].Y, zoom, ox, oy);
            using (Pen under = new Pen(Color.FromArgb(70, 56, 44), (float)Math.Max(3.4, r.Width * zoom + 2.4)))
            using (Pen top = new Pen(r.Paved ? Color.FromArgb(252, 250, 244) : Color.FromArgb(226, 204, 160), (float)Math.Max(1.8, r.Width * zoom)))
            {
                under.LineJoin = LineJoin.Round; top.LineJoin = LineJoin.Round;
                under.StartCap = under.EndCap = LineCap.Round; top.StartCap = top.EndCap = LineCap.Round;
                g.DrawLines(under, pts); g.DrawLines(top, pts);
            }
        }

        // jobs: a red outline where the work is
        foreach (Job j in site.Jobs)
        {
            if (!j.HasRect) continue;
            bool sel = selected != null && selected.Id == j.Mission;
            PointF c = S(j.X, j.Z, zoom, ox, oy);
            if (c.X < -400 || c.Y < -400 || c.X > w + 400 || c.Y > h + 400) continue;
            Color col = j.Done ? Color.FromArgb(70, 130, 70) : JobRed;
            double hw = Math.Max(j.SX, 1) / 2, hh = Math.Max(j.SZ, 1) / 2, ca = Math.Cos(j.Yaw * Math.PI / 180), sa = Math.Sin(j.Yaw * Math.PI / 180);
            if (Math.Max(hw, hh) * zoom < 5) { hw = 5 / zoom; hh = 5 / zoom; }
            PointF[] q = new PointF[4];
            double[,] cs = { { -1, -1 }, { 1, -1 }, { 1, 1 }, { -1, 1 } };
            for (int i = 0; i < 4; i++)
            {
                double lx = cs[i, 0] * hw, lz = cs[i, 1] * hh;
                q[i] = S(j.X + lx * ca + lz * sa, j.Z - lx * sa + lz * ca, zoom, ox, oy);
            }
            using (Brush fill = new SolidBrush(Color.FromArgb(sel ? 90 : 45, col)))
            using (Pen line = new Pen(col, sel ? 3.5f : 2.2f)) { g.FillPolygon(fill, q); g.DrawPolygon(line, q); }
        }

        // machines parked on the site
        if (zoom >= 0.9)
            foreach (Mach m in site.Machines)
            {
                PointF p = S(m.X, m.Z, zoom, ox, oy);
                if (p.X < -30 || p.Y < -30 || p.X > w + 30 || p.Y > h + 30) continue;
                float s = bigView ? 6 : 5;
                PointF[] tri = { new PointF(p.X, p.Y - s), new PointF(p.X + s, p.Y + s), new PointF(p.X - s, p.Y + s) };
                g.FillPolygon(Brushes.White, tri);
                using (Pen line = new Pen(Ink, 1.3f)) g.DrawPolygon(line, tri);
                if (bigView && zoom >= 3) Label(g, m.Name.Replace('_', ' '), p.X + 8, p.Y - 8, 9, Ink, false);
            }

        // trail
        if (trail.Count > 1)
        {
            long tnow = clock.ElapsedMilliseconds;
            PointF prev = S(trail[0].X, trail[0].Y, zoom, ox, oy);
            for (int i = 1; i < trail.Count; i++)
            {
                PointF cur = S(trail[i].X, trail[i].Y, zoom, ox, oy);
                int a = (int)(230 * (1 - (tnow - trailAt[i]) / (double)TrailMs));
                if (a > 8)
                    using (Pen tp = new Pen(Color.FromArgb(a, 230, 120, 20), bigView ? 2.5f : 2f)) { tp.StartCap = tp.EndCap = LineCap.Round; g.DrawLine(tp, prev, cur); }
                prev = cur;
            }
        }

        // signs
        if (zoom >= 1.4)
            foreach (Sign s in site.Signs)
            {
                PointF p = S(s.X, s.Z, zoom, ox, oy);
                if (p.X < -50 || p.Y < -20 || p.X > w + 50 || p.Y > h + 20) continue;
                g.FillEllipse(Brushes.White, p.X - 3.5f, p.Y - 3.5f, 7, 7);
                using (Pen line = new Pen(Ink, 1.3f)) g.DrawEllipse(line, p.X - 3.5f, p.Y - 3.5f, 7, 7);
                if (bigView || zoom >= 2.5) Label(g, s.Text, p.X + 7, p.Y - 8, 9, Ink, false);
            }

        // job names
        foreach (Mission m in site.Missions)
        {
            if (!m.HasPos) continue;
            PointF p = S(m.X, m.Z, zoom, ox, oy);
            if (p.X < -100 || p.Y < -30 || p.X > w + 100 || p.Y > h + 30) continue;
            bool sel = selected == m;
            if (!bigView && !sel && !m.Tracked && zoom < 1.5) continue;
            float size = bigView ? (sel ? 13.5f : 11.5f) : 10f;
            Label(g, m.Title, p.X, p.Y - 14 - size, size, JobRed, true);
        }

        // waypoint; on the minimap it sticks to the edge when out of view
        if (hasWp)
        {
            PointF p = S(wpX, wpZ, zoom, ox, oy);
            float mx = w / 2f, my = h / 2f, lim = Math.Min(w, h) / 2f - 14;
            float dx = p.X - mx, dy = p.Y - my;
            if (!bigView && Math.Max(Math.Abs(dx), Math.Abs(dy)) > lim)
            {
                float k = lim / Math.Max(Math.Abs(dx), Math.Abs(dy));
                p = new PointF(mx + dx * k, my + dy * k);
            }
            PointF[] d = { new PointF(p.X, p.Y - 9), new PointF(p.X + 8, p.Y), new PointF(p.X, p.Y + 9), new PointF(p.X - 8, p.Y) };
            g.FillPolygon(Brushes.Magenta, d);
            using (Pen line = new Pen(Color.White, 2)) g.DrawPolygon(line, d);
            if (hasPos) Label(g, Math.Sqrt((wpX - px) * (wpX - px) + (wpZ - pz) * (wpZ - pz)).ToString("0") + " m  " + CellName(wpX, wpZ), p.X + 11, p.Y - 8, 9.5f, Ink, false);
        }

        // you
        if (hasPos)
        {
            PointF p = new PointF((float)(pmx * zoom + ox), (float)(pmy * zoom + oy));
            double dx = flipX ? -hx : hx, dy = flipZ ? -hz : hz, n = Math.Sqrt(dx * dx + dy * dy);
            dx /= n; dy /= n;
            float sz = bigView ? 14 : 12;
            PointF[] tri = {
                new PointF(p.X + (float)(dx * sz), p.Y + (float)(dy * sz)),
                new PointF(p.X + (float)((-dx * 0.7 - dy * 0.65) * sz), p.Y + (float)((-dy * 0.7 + dx * 0.65) * sz)),
                new PointF(p.X - (float)(dx * 0.25 * sz), p.Y - (float)(dy * 0.25 * sz)),
                new PointF(p.X + (float)((-dx * 0.7 + dy * 0.65) * sz), p.Y + (float)((-dy * 0.7 - dx * 0.65) * sz)) };
            bool stale = clock.ElapsedMilliseconds - posAt > 3000;
            using (Brush fill = new SolidBrush(stale ? Color.FromArgb(150, 150, 150) : Color.FromArgb(214, 40, 34)))
            using (Pen line = new Pen(Color.White, 2.2f)) { line.LineJoin = LineJoin.Round; g.FillPolygon(fill, tri); g.DrawPolygon(line, tri); }
            if (bigView) Label(g, stale ? "you (last position)" : "you", p.X + 14, p.Y + 4, 9.5f, JobRed, false);
        }
        else if (site.HasSpawn && bigView)
        {
            PointF p = S(site.SpawnX, site.SpawnZ, zoom, ox, oy);
            using (Pen sp = new Pen(JobRed, 2)) g.DrawEllipse(sp, p.X - 6, p.Y - 6, 12, 12);
            Label(g, "start", p.X + 9, p.Y - 8, 9.5f, JobRed, false);
        }

        if (bigView) DrawChrome(g, w, h, zoom, panel);
        else if (!hasPos) Label(g, site.Name + "  (no position)", 8, 6, 9.5f, Ink, false);
        else
        {
            string cell = CellName(px, pz);
            if (cell.Length > 0)
            {
                SizeF cs = g.MeasureString(cell, fBig);
                using (Brush back = new SolidBrush(Color.FromArgb(235, Paper))) g.FillRectangle(back, w - cs.Width - 12, h - cs.Height - 8, cs.Width + 6, cs.Height + 2);
                using (Brush ink = new SolidBrush(Ink)) g.DrawString(cell, fBig, ink, w - cs.Width - 9, h - cs.Height - 7);
            }
        }
        Frame(g, w, h);
    }

    // title, north arrow, scale, legend, help and the list of jobs
    void DrawChrome(Graphics g, int w, int h, double zoom, bool panel)
    {
        int mapW = panel ? w - PanelW : w;
        using (Brush paper = new SolidBrush(Color.FromArgb(238, Paper)))
        using (Brush ink = new SolidBrush(Ink))
        using (Pen inkPen = new Pen(Ink, 1.5f))
        {
            // title
            string st = hasPos ? string.Format(CultureInfo.InvariantCulture, "you are in {4}   (x {0:0}, z {1:0}, height {2:0.0} m, {3})", px, pz, height, posMod, CellName(px, pz))
                               : "no position yet: sit in a tracked mod machine";
            if (site.Note.Length > 0) st += "   |   " + site.Note;
            if (clock.ElapsedMilliseconds - tpMsgAt < 5000) st += "   |   " + tpMsg;
            float tw = Math.Max(g.MeasureString(site.Name, fBig).Width, g.MeasureString(st, fSmall).Width) + 24;
            g.FillRectangle(paper, 10, 10, tw, 50); g.DrawRectangle(inkPen, 10, 10, tw, 50);
            g.DrawString(site.Name, fBig, ink, 18, 12); g.DrawString(st, fSmall, ink, 20, 38);

            // north arrow and scale
            double gstep = 10;
            foreach (double s in new double[] { 10, 25, 50, 100, 250, 500, 1000 }) { gstep = s; if (s * zoom >= 70) break; }
            float bar = (float)(gstep * zoom), bw = bar + 70, bx = mapW - bw - 12;
            g.FillRectangle(paper, bx, 10, bw, 50); g.DrawRectangle(inkPen, bx, 10, bw, 50);
            PointF[] north = { new PointF(bx + 22, 16), new PointF(bx + 31, 38), new PointF(bx + 22, 33), new PointF(bx + 13, 38) };
            if (flipZ) for (int i = 0; i < 4; i++) north[i].Y = 54 - north[i].Y;
            g.FillPolygon(ink, north); g.DrawString("N", fBold, ink, bx + 14, flipZ ? 8 : 38);
            using (Pen bp = new Pen(Ink, 3)) g.DrawLine(bp, bx + 52, 44, bx + 52 + bar, 44);
            g.DrawString(gstep.ToString("0") + " m", fSmall, ink, bx + 52, 22);

            // legend and help
            string help = "drag: pan     wheel or + -: zoom     F or double-click: follow you     right-click: waypoint     [ ]: minimap zoom     R: resources on/off     M or Esc: close" + (teleport ? "     Ctrl+click: teleport (on foot)" : "") + (fill ? "     G: fill the bed with " + fillMaterial : "");
            float lw = Math.Min(mapW - 20, Math.Max(560, g.MeasureString(help, fSmall).Width + 20));
            g.FillRectangle(paper, 10, h - 62, lw, 52); g.DrawRectangle(inkPen, 10, h - 62, lw, 52);
            string[] names = { "road", "trail", "water", "woods", "grass", "rock", "job", "machine", "gravel", "sand", "road mix", "ore" };
            Color[] cols = { Color.FromArgb(252, 250, 244), Color.FromArgb(224, 202, 160), Color.FromArgb(100, 174, 232), Color.FromArgb(92, 152, 88),
                             Color.FromArgb(178, 206, 130), Color.FromArgb(208, 202, 186), Color.FromArgb(70, JobRed), Color.White,
                             ResColor("gravel"), ResColor("sand"), ResColor("roadmix"), ResColor("ore") };
            float lx = 20;
            for (int i = 0; i < names.Length; i++)
            {
                using (Brush b = new SolidBrush(cols[i])) g.FillRectangle(b, lx, h - 54, 20, 12);
                using (Pen p = new Pen(i == 6 ? JobRed : Ink, i == 6 ? 2f : 1f)) g.DrawRectangle(p, lx, h - 54, 20, 12);
                g.DrawString(names[i], fSmall, ink, lx + 24, h - 57);
                lx += 34 + g.MeasureString(names[i], fSmall).Width;
            }
            g.DrawString(help, fSmall, ink, 18, h - 34);

            if (!panel) return;
            // jobs
            panelRows.Clear();
            Rectangle pr = new Rectangle(w - PanelW, 0, PanelW, h);
            using (Brush solid = new SolidBrush(Paper)) g.FillRectangle(solid, pr);
            g.DrawLine(inkPen, pr.Left, 0, pr.Left, h);
            g.DrawString("JOBS", fBig, ink, pr.Left + 14, 12);
            g.DrawString("click to find on the map", fSmall, ink, pr.Left + 16, 38);
            Region old = g.Clip;
            g.SetClip(new Rectangle(pr.Left + 1, 62, PanelW - 2, h - 64));
            float y = 66 - panelScroll, tw2 = PanelW - 32;
            using (Brush red = new SolidBrush(JobRed))
            using (Brush green = new SolidBrush(Color.FromArgb(50, 120, 60)))
            using (Brush selBack = new SolidBrush(Color.FromArgb(60, JobRed)))
            {
                foreach (Mission m in site.Missions)
                {
                    float top = y;
                    bool sel = selected == m, allDone = m.Jobs.Count > 0;
                    foreach (Job j in m.Jobs) if (!j.Done) allDone = false;
                    float rowH = 24 + m.Jobs.Count * 18 + 8;
                    SizeF bs = SizeF.Empty;
                    if (sel && m.Brief.Length > 0) { bs = g.MeasureString(m.Brief, fSmall, (int)tw2); rowH += bs.Height + 6; }
                    if (sel) g.FillRectangle(selBack, pr.Left + 6, top, PanelW - 12, rowH - 4);
                    string pay = m.Pay > 0 ? "$ " + m.Pay.ToString("#,0", CultureInfo.InvariantCulture) : "";
                    g.DrawString((allDone ? "\u2713 " : "") + m.Title + (m.Tracked ? "  \u2605" : ""), fBold, allDone ? green : red, pr.Left + 14, y + 2);
                    g.DrawString(pay, fBold, ink, pr.Right - 16 - g.MeasureString(pay, fBold).Width, y + 2);
                    y += 24;
                    foreach (Job j in m.Jobs)
                    {
                        string t = (j.Done ? "\u2713 " : "\u2022 ") + (j.Sheet.Length > 0 ? j.Sheet : j.Kind + " " + j.Name);
                        if (j.HasRect && CellName(j.X, j.Z).Length > 0) t += "  [" + CellName(j.X, j.Z) + "]";
                        g.DrawString(t, fSmall, j.Done ? green : ink, pr.Left + 22, y);
                        y += 18;
                    }
                    if (sel && m.Brief.Length > 0) { g.DrawString(m.Brief, fSmall, ink, new RectangleF(pr.Left + 16, y + 2, tw2, bs.Height + 4)); y += bs.Height + 6; }
                    y += 8;
                    panelRows.Add(new KeyValuePair<Rectangle, Mission>(new Rectangle(pr.Left, (int)top, PanelW, (int)(y - top)), m));
                    using (Pen sep = new Pen(Color.FromArgb(70, Ink), 1)) g.DrawLine(sep, pr.Left + 12, y - 4, pr.Right - 12, y - 4);
                }
            }
            float total = y + panelScroll - 66, room = h - 70;
            if (panelScroll > Math.Max(0, total - room)) { panelScroll = (int)Math.Max(0, total - room); dirty = true; }
            g.Clip = old;
        }
    }

    static Color ResColor(string mat)
    {
        if (mat.Contains("gravel")) return Color.FromArgb(255, 140, 0);
        if (mat == "sand") return Color.FromArgb(250, 220, 40);
        if (mat == "roadmix") return Color.FromArgb(160, 90, 210);
        return Color.FromArgb(0, 190, 205); // ore and anything else
    }

    // deposits of material worth digging, as a tinted band with its name and grid cell
    void DrawResources(Graphics g, int w, int h, double zoom, double ox, double oy, bool bigView)
    {
        List<Res> named = new List<Res>();
        foreach (Res r in site.Resources)
        {
            PointF[] pts = new PointF[Math.Max(2, r.Pts.Count)];
            for (int i = 0; i < r.Pts.Count; i++) pts[i] = S(r.Pts[i].X, r.Pts[i].Y, zoom, ox, oy);
            if (r.Pts.Count == 1) pts[1] = new PointF(pts[0].X + 0.1f, pts[0].Y);
            PointF mid = pts[pts.Length / 2];
            if (mid.X < -300 || mid.Y < -300 || mid.X > w + 300 || mid.Y > h + 300) continue;
            Color c = ResColor(r.Mat);
            float wide = (float)Math.Max(6, 2 * r.R * zoom);
            using (Pen rim = new Pen(Color.FromArgb(200, c), wide + 3)) using (Pen fill = new Pen(Color.FromArgb(255, Color.FromArgb((c.R + 255) / 2, (c.G + 255) / 2, (c.B + 255) / 2)), wide))
            {
                rim.LineJoin = fill.LineJoin = LineJoin.Round; rim.StartCap = rim.EndCap = fill.StartCap = fill.EndCap = LineCap.Round;
                System.Drawing.Drawing2D.GraphicsState st = g.Save();
                g.DrawLines(rim, pts);
                using (Pen soft = new Pen(Color.FromArgb(110, c), wide)) { soft.LineJoin = LineJoin.Round; soft.StartCap = soft.EndCap = LineCap.Round; g.DrawLines(soft, pts); }
                g.Restore(st);
            }
            // one name per deposit: thin layers painted over or beside a named one of the same material stay unnamed
            bool near = false;
            foreach (Res o in named) if (o.Mat == r.Mat && Math.Abs(o.Pts[o.Pts.Count / 2].X - r.Pts[r.Pts.Count / 2].X) + Math.Abs(o.Pts[o.Pts.Count / 2].Y - r.Pts[r.Pts.Count / 2].Y) < 120) { near = true; break; }
            if (near) continue;
            named.Add(r);
            PointF wm = r.Pts[r.Pts.Count / 2];
            string name = r.Mat.Replace('_', ' ') + (bigView ? "  " + CellName(wm.X, wm.Y) : "");
            Label(g, name, mid.X, mid.Y - 8, bigView ? 10.5f : 9f, Color.FromArgb(c.R * 5 / 10, c.G * 5 / 10, c.B * 5 / 10), true);
        }
    }

    // The location grid: square cells, columns A to Z from the west edge and rows 1 to 100 from the north edge.
    // The cell is the smallest round size that keeps the whole site inside 26 columns and 100 rows.
    double GridCell()
    {
        foreach (double c in new double[] { 10, 20, 25, 50, 100, 200, 250, 500, 1000, 2000 })
            if (site.SX / c <= 26 && site.SZ / c <= 100) return c;
        return 5000;
    }

    string CellName(double x, double z)
    {
        if (site == null) return "";
        double c = GridCell();
        int col = (int)Math.Floor((x - site.X0) / c), row = (int)Math.Floor((z - site.Z0) / c);
        if (col < 0 || row < 0 || col > 25 || row > 99 || x > site.X0 + site.SX || z > site.Z0 + site.SZ) return "";
        return ((char)('A' + col)).ToString() + (row + 1).ToString();
    }

    void DrawGrid(Graphics g, int w, int h, double zoom, double ox, double oy)
    {
        double c = GridCell();
        int cols = (int)Math.Ceiling(site.SX / c - 1e-6), rows = (int)Math.Ceiling(site.SZ / c - 1e-6);
        g.SmoothingMode = SmoothingMode.None;
        using (Pen gp = new Pen(Color.FromArgb(85, 60, 44, 30), 1))
        {
            for (int i = 1; i < cols; i++)
            {
                PointF a = S(site.X0 + i * c, site.Z0, zoom, ox, oy), b = S(site.X0 + i * c, site.Z0 + site.SZ, zoom, ox, oy);
                if (a.X >= 0 && a.X <= w) g.DrawLine(gp, a.X, Math.Max(0, Math.Min(a.Y, b.Y)), a.X, Math.Min(h, Math.Max(a.Y, b.Y)));
            }
            for (int j = 1; j < rows; j++)
            {
                PointF a = S(site.X0, site.Z0 + j * c, zoom, ox, oy), b = S(site.X0 + site.SX, site.Z0 + j * c, zoom, ox, oy);
                if (a.Y >= 0 && a.Y <= h) g.DrawLine(gp, Math.Max(0, Math.Min(a.X, b.X)), a.Y, Math.Min(w, Math.Max(a.X, b.X)), a.Y);
            }
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (c * zoom < 34) return; // cells too small on screen for their names
        using (Brush halo = new SolidBrush(Color.FromArgb(150, 255, 250, 235)))
        using (Brush ink = new SolidBrush(Color.FromArgb(215, 50, 36, 24)))
            for (int i = 0; i < cols && i < 26; i++)
                for (int j = 0; j < rows && j < 100; j++)
                {
                    PointF a = S(site.X0 + i * c, site.Z0 + j * c, zoom, ox, oy), b = S(site.X0 + (i + 1) * c, site.Z0 + (j + 1) * c, zoom, ox, oy);
                    float left = Math.Min(a.X, b.X), top = Math.Min(a.Y, b.Y);
                    if (left > w || top > h || left < -c * zoom || top < -c * zoom) continue;
                    string name = ((char)('A' + i)).ToString() + (j + 1).ToString();
                    g.FillRectangle(halo, left + 2, top + 2, name.Length * 6.2f + 4, 12);
                    g.DrawString(name, fGrid, ink, left + 2, top + 1);
                }
    }

    PointF S(double x, double z, double zoom, double ox, double oy)
    {
        double mx, my; W2M(x, z, out mx, out my);
        return new PointF((float)(mx * zoom + ox), (float)(my * zoom + oy));
    }

    // text with a pale outline, readable over the map; centred on x when asked
    void Label(Graphics g, string s, float x, float y, float size, Color c, bool centre)
    {
        using (GraphicsPath path = new GraphicsPath())
        using (StringFormat sf = new StringFormat())
        {
            if (centre) sf.Alignment = StringAlignment.Center;
            path.AddString(s, labelFamily, (int)FontStyle.Bold, size * g.DpiY / 72f, new PointF(x, y), sf);
            using (Pen halo = new Pen(Color.FromArgb(235, 255, 252, 240), 3.5f)) { halo.LineJoin = LineJoin.Round; g.DrawPath(halo, path); }
            using (Brush b = new SolidBrush(c)) g.FillPath(b, path);
        }
    }

    static void Frame(Graphics g, int w, int h)
    {
        using (Pen p = new Pen(Ink, 3)) g.DrawRectangle(p, 1, 1, w - 3, h - 3);
    }

    // Renders both views to PNG files without showing a window (for testing).
    public void Shot(string prefix, int pick)
    {
        Stopwatch sw = Stopwatch.StartNew();
        ReadLog(); px = tx; pz = tz;
        long load = sw.ElapsedMilliseconds;
        using (Bitmap b = new Bitmap(miniSize, miniSize, PixelFormat.Format32bppPArgb))
        using (Graphics g = Graphics.FromImage(b)) { Draw(g, b.Width, b.Height, false); b.Save(prefix + "_mini.png", ImageFormat.Png); }
        using (Bitmap b = new Bitmap(2240, 1260, PixelFormat.Format32bppPArgb))
        using (Graphics g = Graphics.FromImage(b))
        {
            if (site != null)
            {
                bigZoom = Math.Min((b.Width - PanelW) / site.SX, b.Height / site.SZ) * 0.96;
                bigCx = site.SX / 2 + PanelW / 2.0 / bigZoom; bigCy = site.SZ / 2; follow = false;
                if (pick >= 0 && pick < site.Missions.Count) selected = site.Missions[pick];
            }
            Draw(g, b.Width, b.Height, true); b.Save(prefix + "_big.png", ImageFormat.Png);
            if (site != null && selected != null && selected.HasPos)
            {
                double mx, my; W2M(selected.X, selected.Z, out mx, out my);
                bigZoom = 4; bigCx = mx + PanelW / 2.0 / bigZoom; bigCy = my; hasWp = true; wpX = selected.X; wpZ = selected.Z;
                Draw(g, b.Width, b.Height, true); b.Save(prefix + "_zoom.png", ImageFormat.Png);
            }
            sw.Restart();
            for (int i = 0; i < 20; i++) { bigCx += 3; Draw(g, b.Width, b.Height, true); }
            double still = sw.ElapsedMilliseconds / 20.0;
            fine = true; sw.Restart();
            for (int i = 0; i < 5; i++) Draw(g, b.Width, b.Height, true);
            double smooth = sw.ElapsedMilliseconds / 5.0; fine = false;
            dragging = true; sw.Restart();
            for (int i = 0; i < 20; i++) { bigCx += 3; Draw(g, b.Width, b.Height, true); }
            double drag = sw.ElapsedMilliseconds / 20.0;
            dragging = false; sw.Restart();
            for (int i = 0; i < 20; i++) Draw(g, miniSize, miniSize, false);
            File.WriteAllText(prefix + "_time.txt", "load " + load + " ms, big frame " + still + " ms, smooth pass " + smooth + " ms, while dragging " + drag + " ms, mini " + sw.ElapsedMilliseconds / 20.0 + " ms\r\n");
        }
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Dirt Town\dirttown.log");
        List<string> dirs = new List<string>();
        bool always = false; string shot = null; int pick = -1;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--log" && i + 1 < args.Length) log = args[++i];
            else if (args[i] == "--sites" && i + 1 < args.Length) dirs.Add(args[++i]);
            else if (args[i] == "--shot" && i + 1 < args.Length) shot = args[++i];
            else if (args[i] == "--pick" && i + 1 < args.Length) pick = int.Parse(args[++i]);
            else if (args[i] == "--always") always = true;
        }
        Overlay.SetProcessDPIAware();
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        Application.EnableVisualStyles();
        Overlay o = new Overlay(log, dirs, always);
        if (shot != null) { o.Shot(shot, pick); return; }
        bool first;
        using (Mutex one = new Mutex(true, "DirtTownMinimapOverlay", out first))
        {
            if (!first) return; // already running
            Application.Run(o);
        }
    }
}
