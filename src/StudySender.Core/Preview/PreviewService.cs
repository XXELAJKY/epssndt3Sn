using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using StudySender.Core.Config;
using StudySender.Core.Dicom;
using StudySender.Core.Transfer;

namespace StudySender.Core.Preview;

public enum PreviewKind { Image, Pdf, Sr, None }

public sealed record SrNode(string Type, string Name, string Value, List<SrNode> Children);
public sealed record RenderedImage(byte[] Png, int Frames, int Width, int Height, double Wc, double Ww);

/// <summary>Náhľad nie je dostupný (nepodporovaný formát/kompresia). Správa je po slovensky a bez údajov o pacientovi.</summary>
public sealed class PreviewUnavailableException(string message) : Exception(message);

/// <summary>
/// [ZMENA 0.8.0 NÁHĽAD] Náhľad štúdií: sťahuje len jednotlivé objekty (C-GET) do dočasnej cache s krátkou životnosťou, vykresľuje obraz do PNG,
/// vyťahuje PDF z objektu Encapsulated PDF a čitateľný strom z SR. DICOM sa nemení, nič sa neodosiela. Zaťaženie PACS obmedzuje semafor.
/// </summary>
public sealed class PreviewService(ConfigStore config)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private SemaphoreSlim _sem = new(2);
    private int _semN = 2;
    private DateTimeOffset _lastSweep = DateTimeOffset.MinValue;

    private string Dir()
    {
        var g = config.GetSetting<GeneralSettings>("general");
        var root = string.IsNullOrWhiteSpace(g.CacheDir) ? Path.Combine(Path.GetTempPath(), "StudySenderCache") : g.CacheDir;
        var d = Path.Combine(root, "preview");
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>Pri štarte služby sa zvyšky náhľadov zmažú.</summary>
    public void Purge() { try { Directory.Delete(Dir(), true); } catch { } }

    private SemaphoreSlim Sem(int n)
    {
        if (n != _semN) { _sem = new SemaphoreSlim(n); _semN = n; }
        return _sem;
    }

    private static string Key(int pacsId, string study, string series, string sop)
        => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{pacsId}|{study}|{series}|{sop}")));

    /// <summary>Vráti cestu k súboru objektu v cache; ak tam nie je, stiahne ho (max. N súbežne).</summary>
    public async Task<string> EnsureAsync(PacsSource pacs, string callingAe, string study, string series, string sop, CancellationToken ct)
    {
        var f = config.Features();
        var path = Path.Combine(Dir(), Key(pacs.Id, study, series, sop) + ".dcm");
        Sweep(f);
        var gate = _locks.GetOrAdd(path, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(ct);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0) { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); return path; }
            var sem = Sem(f.PreviewConcurrency);
            await sem.WaitAsync(ct);
            try
            {
                var tmp = path + ".part";
                var r = await DicomOps.GetInstanceAsync(new DicomPeer(pacs.Host, pacs.Port, pacs.Ae), callingAe, study, series, sop, tmp, ct);
                if (!r.Ok) { try { File.Delete(tmp); } catch { } throw new PreviewUnavailableException(r.Message); }
                File.Move(tmp, path, true);
                return path;
            }
            finally { sem.Release(); }
        }
        finally { gate.Release(); }
    }

    /// <summary>Zmaže súbory staršie než nastavená životnosť a pri prekročení limitu MB najstaršie.</summary>
    private void Sweep(FeatureSettings f)
    {
        if (DateTimeOffset.Now - _lastSweep < TimeSpan.FromSeconds(30)) return;
        _lastSweep = DateTimeOffset.Now;
        try
        {
            var files = new DirectoryInfo(Dir()).GetFiles().OrderBy(x => x.LastAccessTimeUtc).ToList();
            var limit = DateTime.UtcNow - TimeSpan.FromMinutes(f.PreviewCacheMin);
            foreach (var x in files.Where(x => x.LastAccessTimeUtc < limit).ToList()) { try { x.Delete(); files.Remove(x); } catch { } }
            var total = files.Sum(x => x.Length); var cap = (long)f.PreviewCacheMb * 1024 * 1024;
            foreach (var x in files) { if (total <= cap) break; try { total -= x.Length; x.Delete(); } catch { } }
        }
        catch { /* upratovanie nesmie zhodiť náhľad */ }
    }

    // ---------- rozpoznanie ----------

    public static PreviewKind Classify(DicomDataset ds)
    {
        var sc = ds.GetSingleValueOrDefault(DicomTag.SOPClassUID, "");
        if (sc == "1.2.840.10008.5.1.4.1.1.104.1") return PreviewKind.Pdf;
        if (sc.StartsWith("1.2.840.10008.5.1.4.1.1.88.", StringComparison.Ordinal)) return PreviewKind.Sr;
        if (ds.Contains(DicomTag.PixelData)) return PreviewKind.Image;
        return PreviewKind.None;
    }

    public static PreviewKind Classify(string file) => Classify(DicomFile.Open(file, FileReadOption.ReadLargeOnDemand).Dataset);

    // ---------- obraz ----------

    public RenderedImage Render(string file, int max, double? wc, double? ww, int frame)
    {
        var df = DicomFile.Open(file);
        var ds = df.Dataset;
        if (Classify(ds) != PreviewKind.Image) throw new PreviewUnavailableException("Objekt nie je obraz.");
        var ts = ds.InternalTransferSyntax;
        if (ts != DicomTransferSyntax.ExplicitVRLittleEndian && ts != DicomTransferSyntax.ImplicitVRLittleEndian)
        {
            try { ds = ds.Clone(DicomTransferSyntax.ExplicitVRLittleEndian); }
            catch (Exception) { throw new PreviewUnavailableException("Náhľad nie je dostupný (nepodporovaná kompresia obrazu)."); }
        }
        var px = DicomPixelData.Create(ds);
        int w = px.Width, h = px.Height, spp = px.SamplesPerPixel, bits = px.BitsAllocated;
        var frames = Math.Max(1, px.NumberOfFrames);
        if (frame < 0 || frame >= frames) frame = 0;
        if (w <= 0 || h <= 0 || (long)w * h > 100_000_000) throw new PreviewUnavailableException("Náhľad nie je dostupný (neplatné rozmery obrazu).");
        var data = px.GetFrame(frame).Data;
        var photo = px.PhotometricInterpretation.Value;
        var scale = Math.Max(1.0, Math.Max(w, h) / (double)Math.Clamp(max, 32, 2048));
        int ow = Math.Max(1, (int)(w / scale)), oh = Math.Max(1, (int)(h / scale));

        if (spp == 3 && bits == 8 && (photo == "RGB" || photo == "YBR_FULL" || photo == "YBR_FULL_422"))
        {
            if (photo != "RGB") throw new PreviewUnavailableException("Náhľad nie je dostupný (farebný model obrazu).");
            var planar = px.PlanarConfiguration == PlanarConfiguration.Planar;
            var rgb = new byte[ow * oh * 3];
            for (var y = 0; y < oh; y++)
                for (var x = 0; x < ow; x++)
                {
                    long sx = Math.Min(w - 1, (long)(x * scale)), sy = Math.Min(h - 1, (long)(y * scale));
                    for (var c = 0; c < 3; c++)
                    {
                        var idx = planar ? c * (long)w * h + sy * w + sx : (sy * w + sx) * 3 + c;
                        rgb[(y * ow + x) * 3 + c] = idx < data.Length ? data[idx] : (byte)0;
                    }
                }
            return new RenderedImage(Png.Encode(ow, oh, rgb, 3), frames, w, h, 0, 0);
        }
        if (spp != 1 || (photo != "MONOCHROME1" && photo != "MONOCHROME2") || (bits != 8 && bits != 16))
            throw new PreviewUnavailableException("Náhľad nie je dostupný (nepodporovaný formát pixelov).");

        var signed = px.PixelRepresentation == PixelRepresentation.Signed;
        var slope = ds.GetSingleValueOrDefault(DicomTag.RescaleSlope, 1.0); if (slope == 0) slope = 1;
        var icpt = ds.GetSingleValueOrDefault(DicomTag.RescaleIntercept, 0.0);
        double Val(long sx, long sy)
        {
            var i = sy * w + sx;
            double v;
            if (bits == 8) v = i < data.Length ? data[i] : 0;
            else { var o = i * 2; v = o + 1 < data.Length ? (signed ? (short)(data[o] | data[o + 1] << 8) : (ushort)(data[o] | data[o + 1] << 8)) : 0; }
            return v * slope + icpt;
        }
        var vals = new double[ow * oh];
        double mn = double.MaxValue, mx = double.MinValue;
        for (var y = 0; y < oh; y++)
            for (var x = 0; x < ow; x++)
            {
                var v = Val(Math.Min(w - 1, (long)(x * scale)), Math.Min(h - 1, (long)(y * scale)));
                vals[y * ow + x] = v; if (v < mn) mn = v; if (v > mx) mx = v;
            }
        double c0, w0;
        if (wc is not null && ww is not null && ww > 0) { c0 = wc.Value; w0 = ww.Value; }
        else if (ds.TryGetValues<double>(DicomTag.WindowCenter, out var wcs) && wcs.Length > 0 && ds.TryGetValues<double>(DicomTag.WindowWidth, out var wws) && wws.Length > 0 && wws[0] > 1) { c0 = wcs[0]; w0 = wws[0]; }
        else { c0 = (mx + mn) / 2; w0 = Math.Max(1, mx - mn); }
        var lo = c0 - w0 / 2; var inv = photo == "MONOCHROME1";
        var gray = new byte[ow * oh];
        for (var i = 0; i < gray.Length; i++)
        {
            var t = Math.Clamp((vals[i] - lo) / w0, 0, 1);
            var g = (byte)Math.Round(t * 255);
            gray[i] = inv ? (byte)(255 - g) : g;
        }
        return new RenderedImage(Png.Encode(ow, oh, gray, 1), frames, w, h, c0, w0);
    }

    // ---------- PDF ----------

    public static byte[] ReadPdf(string file, int maxBytes = 25 * 1024 * 1024)
    {
        var ds = DicomFile.Open(file).Dataset;
        if (Classify(ds) != PreviewKind.Pdf) throw new PreviewUnavailableException("Objekt nie je PDF dokument.");
        var b = ds.GetValues<byte>(DicomTag.EncapsulatedDocument);
        var len = b.Length; while (len > 0 && b[len - 1] == 0) len--;   // DICOM dopĺňa nepárnu dĺžku bajtom 0
        if (len > maxBytes) throw new PreviewUnavailableException("Dokument je príliš veľký na náhľad.");
        if (len < 5 || b[0] != '%' || b[1] != 'P' || b[2] != 'D' || b[3] != 'F') throw new PreviewUnavailableException("Dokument nie je platný PDF súbor.");
        return b.AsSpan(0, len).ToArray();
    }

    // ---------- SR ----------

    public static SrNode ReadSr(string file)
    {
        var ds = DicomFile.Open(file).Dataset;
        if (Classify(ds) != PreviewKind.Sr) throw new PreviewUnavailableException("Objekt nie je štruktúrovaná správa.");
        var budget = 2000;
        var title = Meaning(ds, DicomTag.ConceptNameCodeSequence);
        var root = new SrNode("CONTAINER", title.Length > 0 ? title : "Štruktúrovaná správa", "", []);
        Walk(ds, root, 0, ref budget);
        return root;
    }

    private static string Meaning(DicomDataset ds, DicomTag seq)
        => ds.TryGetSequence(seq, out var s) && s.Items.Count > 0 ? s.Items[0].GetSingleValueOrDefault(DicomTag.CodeMeaning, "") : "";

    private static void Walk(DicomDataset ds, SrNode parent, int depth, ref int budget)
    {
        if (!ds.TryGetSequence(DicomTag.ContentSequence, out var seq) || depth > 12) return;
        foreach (var it in seq.Items)
        {
            if (budget-- <= 0) { parent.Children.Add(new SrNode("TEXT", "…", "(zobrazenie bolo skrátené)", [])); return; }
            var type = it.GetSingleValueOrDefault(DicomTag.ValueType, "");
            var name = Meaning(it, DicomTag.ConceptNameCodeSequence);
            string value = type switch
            {
                "TEXT" => it.GetSingleValueOrDefault(DicomTag.TextValue, ""),
                "NUM" => Num(it),
                "CODE" => Meaning(it, DicomTag.ConceptCodeSequence),
                "DATE" => it.GetSingleValueOrDefault(DicomTag.Date, ""),
                "TIME" => it.GetSingleValueOrDefault(DicomTag.Time, ""),
                "DATETIME" => it.GetSingleValueOrDefault(DicomTag.DateTime, ""),
                "PNAME" => it.GetSingleValueOrDefault(DicomTag.PersonName, ""),
                "UIDREF" => it.GetSingleValueOrDefault(DicomTag.UID, ""),
                "IMAGE" or "COMPOSITE" or "WAVEFORM" => "odkaz na objekt",
                "SCOORD" or "SCOORD3D" or "TCOORD" => "súradnice",
                _ => "",
            };
            var node = new SrNode(type, name, value, []);
            parent.Children.Add(node);
            Walk(it, node, depth + 1, ref budget);
        }
    }

    private static string Num(DicomDataset it)
    {
        if (!it.TryGetSequence(DicomTag.MeasuredValueSequence, out var mv) || mv.Items.Count == 0) return "";
        var v = mv.Items[0].GetSingleValueOrDefault(DicomTag.NumericValue, "");
        var u = Meaning(mv.Items[0], DicomTag.MeasurementUnitsCodeSequence);
        return u.Length > 0 ? $"{v} {u}" : v;
    }
}

/// <summary>Minimálny PNG kódovač (šedotón / RGB, 8 bit) bez externých knižníc.</summary>
public static class Png
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n => { var c = (uint)n; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; return c; }).ToArray();

    private static uint Crc(byte[] type, byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in type) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (var b in data) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    private static void Chunk(Stream o, string type, byte[] data)
    {
        Span<byte> be = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(be, (uint)data.Length); o.Write(be);
        var t = Encoding.ASCII.GetBytes(type); o.Write(t); o.Write(data);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(be, Crc(t, data)); o.Write(be);
    }

    public static byte[] Encode(int w, int h, byte[] pixels, int channels)
    {
        using var o = new MemoryStream();
        o.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)w);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)h);
        ihdr[8] = 8; ihdr[9] = (byte)(channels == 3 ? 2 : 0);
        Chunk(o, "IHDR", ihdr);
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true))
        {
            var stride = w * channels;
            for (var y = 0; y < h; y++) { z.WriteByte(0); z.Write(pixels, y * stride, stride); }
        }
        Chunk(o, "IDAT", raw.ToArray());
        Chunk(o, "IEND", []);
        return o.ToArray();
    }
}
