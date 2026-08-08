using XactDecompile;
using XactDecompile.Formats;

const string WaveDirName = "waves";

var (xgsPath, outDir, waveMode, quiet) = Cli.Parse(args);
if (xgsPath == null) return Cli.Usage();

if (!File.Exists(xgsPath))
{
    Console.Error.WriteLine($"error: global settings file not found: {xgsPath}");
    return 2;
}

string srcDir = Path.GetDirectoryName(Path.GetFullPath(xgsPath)) ?? ".";
string projectName = Path.GetFileNameWithoutExtension(xgsPath);
outDir ??= Path.Combine(srcDir, projectName + "_decompiled");

try
{
    var xgs = Xgs.Load(xgsPath);
    Log($"global settings : {Path.GetFileName(xgsPath)}  " +
        $"({xgs.Categories.Count} categories, {xgs.Variables.Count} variables)");
    Log($"  categories    : {string.Join(", ", xgs.Categories)}");

    // Content banks live next to the global settings file.
    var waveBanks = new List<Xwb>();
    foreach (string f in Directory.GetFiles(srcDir, "*.xwb").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        waveBanks.Add(Xwb.Load(f));
    var soundBanks = new List<Xsb>();
    foreach (string f in Directory.GetFiles(srcDir, "*.xsb").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        soundBanks.Add(Xsb.Load(f));

    if (waveBanks.Count == 0 && soundBanks.Count == 0)
    {
        Console.Error.WriteLine($"error: no .xwb or .xsb files found next to {xgsPath}");
        return 3;
    }

    foreach (var wb in waveBanks)
        Log($"wave bank       : {wb.Name,-12} {wb.Entries.Count,4} waves  " +
            $"{(wb.IsStreaming ? "streaming" : "in-memory")}  align={wb.Alignment}  " +
            $"names={(wb.HasEntryNames ? "yes" : "no")}  " +
            $"formats={string.Join("/", wb.Entries.Select(e => e.Tag).Distinct())}");
    foreach (var sb in soundBanks)
        Log($"sound bank      : {sb.Name,-12} {sb.Sounds.Count,4} sounds {sb.NumCues,4} cues  " +
            $"-> wave banks [{string.Join(", ", sb.WaveBankNames)}]");

    // Every sound bank must find the wave banks it references.
    foreach (var sb in soundBanks)
        foreach (string need in sb.WaveBankNames)
            if (!waveBanks.Any(w => w.Name.Equals(need, StringComparison.OrdinalIgnoreCase)))
                Console.Error.WriteLine(
                    $"warning: sound bank '{sb.Name}' references wave bank '{need}', " +
                    $"which was not found in {srcDir}");

    Directory.CreateDirectory(outDir);

    // ---- waves ----
    int written = 0, skipped = 0;
    foreach (var wb in waveBanks)
    {
        string dir = Path.Combine(outDir, WaveDirName, wb.Name);
        Directory.CreateDirectory(dir);
        foreach (var e in wb.Entries)
        {
            string baseName = wb.EntryName(e.Index);
            try
            {
                if (waveMode is WaveMode.Pcm or WaveMode.Both)
                    File.WriteAllBytes(Path.Combine(dir, baseName + ".wav"),
                                       Wave.BuildDecodedPcmWav(e));
                if (waveMode is WaveMode.Native or WaveMode.Both)
                    File.WriteAllBytes(Path.Combine(dir, baseName + ".native.wav"),
                                       Wave.BuildNativeWav(e));
                written++;
            }
            catch (XactUnsupportedException ex)
            {
                Console.Error.WriteLine($"warning: {wb.Name}[{e.Index}] not exported: {ex.Message}");
                skipped++;
            }
        }
    }
    Log($"waves           : {written} exported, {skipped} skipped  " +
        $"(mode={waveMode.ToString().ToLowerInvariant()})");

    // ---- project ----
    var writer = new XapWriter(xgs, waveBanks, soundBanks, projectName, WaveDirName);
    string xap = writer.Build();
    string xapPath = Path.Combine(outDir, projectName + ".xap");
    File.WriteAllText(xapPath, xap);
    Log($"project         : {xapPath}");
    Console.WriteLine($"done: {xapPath}");
    return 0;
}
catch (XactUnsupportedException ex)
{
    Console.Error.WriteLine($"unsupported: {ex.Message}");
    return 4;
}
catch (XactFormatException ex)
{
    Console.Error.WriteLine($"format error: {ex.Message}");
    return 5;
}

void Log(string m) { if (!quiet) Console.WriteLine(m); }

enum WaveMode { Pcm, Native, Both }

static class Cli
{
    public static (string? xgs, string? outDir, WaveMode mode, bool quiet) Parse(string[] args)
    {
        string? xgs = null, outDir = null;
        var mode = WaveMode.Pcm;
        bool quiet = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "-o" or "--out" when i + 1 < args.Length: outDir = args[++i]; break;
                case "-q" or "--quiet": quiet = true; break;
                case "--waves" when i + 1 < args.Length:
                    mode = args[++i].ToLowerInvariant() switch
                    {
                        "pcm" => WaveMode.Pcm,
                        "native" => WaveMode.Native,
                        "both" => WaveMode.Both,
                        _ => WaveMode.Pcm,
                    };
                    break;
                default:
                    if (!a.StartsWith('-') && xgs == null) xgs = a;
                    break;
            }
        }
        return (xgs, outDir, mode, quiet);
    }

    public static int Usage()
    {
        Console.WriteLine("""
            xactdec -- decompile built XACT content back into a buildable .xap project

            usage: xactdec <global-settings.xgs> [-o <outdir>] [--waves pcm|native|both] [-q]

              <global-settings.xgs>  project root; .xsb and .xwb banks are picked up
                                     from the same directory
              -o, --out              output directory (default: <name>_decompiled)
              --waves pcm            decode to 16-bit PCM (default; what XactBld3 accepts)
              --waves native         keep the stored payload as-is (bit-exact, may be ADPCM)
              --waves both           write both
              -q, --quiet            only print the final path

            Rebuild the result with the XACT build tool, for example:
              XactBld3.exe /WINDOWS /F <name>.xap <outdir>
            """);
        return 1;
    }
}
