using System.Globalization;
using System.Text;
using XactDecompile.Formats;

namespace XactDecompile;

/// <summary>Reconstructs a buildable XACT project (.xap) from built content.</summary>
public sealed class XapWriter
{
    // Volume is stored as one byte on a logarithmic scale. Measured against
    // XactBld3 over the whole -9600..600 range: the stored byte halves every
    // 1200 hundredths of a dB, with 0 dB stored as 180.
    private const double VolumeReferenceByte = 180.0;
    private const double VolumeHundredthsPerHalving = 1200.0;
    private const int VolumeMin = -9600;
    private const int VolumeMax = 600;

    // Measured against XactBld3: the instance-limit behaviour (0-4) occupies
    // bits 3-5 of the stored instance-flags byte.
    private const int BehaviorShift = 3;
    private const int BehaviorReservedMask = 0x07;
    private const int BehaviorMax = 4;

    private readonly Xgs _xgs;
    private readonly List<Xwb> _waveBanks;
    private readonly List<Xsb> _soundBanks;
    private readonly string _globalSettingsName;
    private readonly string _waveDirName;
    private readonly Dictionary<Xsb, Dictionary<int, string>> _soundNames = new();

    public List<string> Notes { get; } = new();

    public XapWriter(Xgs xgs, List<Xwb> waveBanks, List<Xsb> soundBanks,
                     string globalSettingsName, string waveDirName)
    {
        _xgs = xgs;
        _waveBanks = waveBanks;
        _soundBanks = soundBanks;
        _globalSettingsName = globalSettingsName;
        _waveDirName = waveDirName;
    }

    public string Build()
    {
        foreach (var sb in _soundBanks) Validate(sb);
        foreach (var sb in _soundBanks) _soundNames[sb] = SynthesiseSoundNames(sb);

        var s = new StringBuilder();
        WriteHeader(s);
        WriteGlobalSettings(s);
        foreach (var wb in _waveBanks) WriteWaveBank(s, wb);
        foreach (var sb in _soundBanks) WriteSoundBank(s, sb);
        return s.ToString();
    }

    private void Validate(Xsb sb)
    {
        foreach (var snd in sb.Sounds)
        {
            if (snd.HasTracks)
                throw new XactUnsupportedException(
                    $"{Path.GetFileName(sb.Path)}: sound {snd.Index} carries track/event data " +
                    $"(record size {snd.Size}); track and event decoding is not implemented, " +
                    $"so no approximation is emitted");
            if (snd.Category >= _xgs.Categories.Count)
                throw new XactFormatException(
                    $"{Path.GetFileName(sb.Path)}: sound {snd.Index} references category " +
                    $"{snd.Category} but the global settings declare only {_xgs.Categories.Count}");
        }
        foreach (var cue in sb.Cues)
        {
            // offset 0 points at the file signature, so it cannot be a real table:
            // both 0 and -1 are used to mean "no transition table"
            if (cue.IsComplex && cue.TransitionOffset != 0 && cue.TransitionOffset != Xsb.NoOffset)
                throw new XactUnsupportedException(
                    $"{Path.GetFileName(sb.Path)}: cue '{cue.Name}' has a transition table at " +
                    $"{cue.TransitionOffset}; transition decoding is not implemented");
        }
    }

    /// <summary>
    /// Sound records carry no name in the binary. Names are synthesised, preferring
    /// the cue that references the sound so the project stays readable.
    /// </summary>
    private Dictionary<int, string> SynthesiseSoundNames(Xsb sb)
    {
        var names = new Dictionary<int, string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Claim(int soundIndex, string preferred)
        {
            if (soundIndex < 0 || names.ContainsKey(soundIndex)) return;
            string name = preferred;
            int n = 1;
            while (used.Contains(name)) name = $"{preferred}_{n++}";
            names[soundIndex] = name;
            used.Add(name);
        }

        foreach (var cue in sb.Cues)
        {
            Claim(cue.SoundIndex, cue.Name);
            if (cue.Variation != null)
                foreach (var e in cue.Variation.Entries) Claim(e.SoundIndex, cue.Name);
        }
        foreach (var snd in sb.Sounds) Claim(snd.Index, $"sound_{snd.Index:D4}");
        return names;
    }

    public static int VolumeByteToXap(byte stored)
    {
        if (stored == 0) return VolumeMin;
        double v = VolumeHundredthsPerHalving * Math.Log2(stored / VolumeReferenceByte);
        return Math.Clamp((int)Math.Round(v, MidpointRounding.AwayFromZero), VolumeMin, VolumeMax);
    }

    private static int BehaviorFromInstanceFlags(byte instanceFlags, string cueName)
    {
        if ((instanceFlags & BehaviorReservedMask) != 0)
            throw new XactUnsupportedException(
                $"cue '{cueName}': instance flags 0x{instanceFlags:X2} set bits 0-2, " +
                $"whose meaning has not been determined");
        int behavior = instanceFlags >> BehaviorShift;
        if (behavior > BehaviorMax)
            throw new XactFormatException(
                $"cue '{cueName}': decoded behaviour {behavior} is outside the documented range 0-{BehaviorMax}");
        return behavior;
    }

    private void WriteHeader(StringBuilder s)
    {
        int contentVersion = _soundBanks.Count > 0 ? _soundBanks[0].FormatVersion : 43;
        s.Append("Signature = XACT2;\r\n");
        s.Append("Version = 17;\r\n");
        s.Append($"Content Version = {contentVersion};\r\n");
        s.Append("Release = November 2007;\r\n\r\n");
        s.Append("Options\r\n{\r\n");
        s.Append("    Verbose Report = 0;\r\n");
        s.Append("    Generate C/C++ Headers = 0;\r\n");
        s.Append("}\r\n\r\n");
    }

    private void WriteGlobalSettings(StringBuilder s)
    {
        s.Append("Global Settings\r\n{\r\n");
        s.Append($"    Windows File = {_globalSettingsName}.xgs;\r\n");
        s.Append("    Exclude Category Names = 0;\r\n");
        s.Append("    Exclude Variable Names = 0;\r\n");
        s.Append("    Last Modified Low = 0;\r\n");
        s.Append("    Last Modified High = 0;\r\n");

        foreach (string cat in _xgs.Categories)
        {
            bool isGlobal = cat.Equals("Global", StringComparison.Ordinal);
            s.Append("\r\n    Category\r\n    {\r\n");
            s.Append($"        Name = {cat};\r\n");
            s.Append("        Public = 1;\r\n");
            s.Append($"        Background Music = {(cat.Equals("Music", StringComparison.Ordinal) ? 1 : 0)};\r\n");
            s.Append("        Volume = 0;\r\n\r\n");
            s.Append("        Category Entry\r\n        {\r\n");
            if (!isGlobal) s.Append("            Name = Global;\r\n");
            s.Append("        }\r\n\r\n");
            s.Append("        Instance Limit\r\n        {\r\n");
            s.Append("            Max Instances = 255;\r\n");
            s.Append("            Behavior = 0;\r\n\r\n");
            s.Append("            Crossfade\r\n            {\r\n");
            s.Append("                Fade In = 0;\r\n");
            s.Append("                Fade Out = 0;\r\n");
            s.Append("                Crossfade Type = 0;\r\n");
            s.Append("            }\r\n        }\r\n    }\r\n");
        }
        s.Append("}\r\n\r\n");
    }

    private void WriteWaveBank(StringBuilder s, Xwb wb)
    {
        s.Append("Wave Bank\r\n{\r\n");
        s.Append($"    Name = {wb.Name};\r\n");
        s.Append($"    Windows File = {wb.Name}.xwb;\r\n");
        s.Append("    Windows Bank Path Edited = 1;\r\n");
        s.Append($"    Seek Tables = {(wb.HasSeekTables ? 1 : 0)};\r\n");
        s.Append($"    Entry Names = {(wb.HasEntryNames ? 1 : 0)};\r\n");
        s.Append($"    Streaming = {(wb.IsStreaming ? 1 : 0)};\r\n");
        s.Append("    Compact = 0;\r\n");
        s.Append("    Compression Preset Name = <none>;\r\n");
        s.Append("    Bank Last Revised Low = 0;\r\n");
        s.Append("    Bank Last Revised High = 0;\r\n");

        for (int i = 0; i < wb.Entries.Count; i++)
        {
            string name = wb.EntryName(i);
            string file = Path.Combine(_waveDirName, wb.Name, name + ".wav").Replace('/', '\\');
            s.Append("\r\n    Wave\r\n    {\r\n");
            s.Append($"        Name = {name};\r\n");
            s.Append($"        File = {file};\r\n");
            s.Append("        Build Settings Last Modified Low = 0;\r\n");
            s.Append("        Build Settings Last Modified High = 0;\r\n");
            s.Append("    }\r\n");
        }
        s.Append("}\r\n\r\n");
    }

    private void WriteSoundBank(StringBuilder s, Xsb sb)
    {
        var names = _soundNames[sb];
        s.Append("Sound Bank\r\n{\r\n");
        s.Append($"    Name = {sb.Name};\r\n");
        s.Append($"    Windows File = {sb.Name}.xsb;\r\n");
        s.Append("    Windows Bank Path Edited = 1;\r\n");
        s.Append("    Exclude Cue Names = 0;\r\n");
        s.Append("    Bank Last Modified Low = 0;\r\n");
        s.Append("    Bank Last Modified High = 0;\r\n");
        s.Append("    Header Last Modified Low = 0;\r\n");
        s.Append("    Header Last Modified High = 0;\r\n");

        foreach (var snd in sb.Sounds)
        {
            string bankName = snd.WaveBankIndex < sb.WaveBankNames.Count
                ? sb.WaveBankNames[snd.WaveBankIndex]
                : throw new XactFormatException(
                    $"{Path.GetFileName(sb.Path)}: sound {snd.Index} references wave bank " +
                    $"{snd.WaveBankIndex}, which the bank does not list");
            // "Bank Index" is resolved against the wave bank list of the whole
            // project, not against the sound bank's own table, so it must be the
            // position of the bank in this .xap.
            int projectBankIndex = _waveBanks.FindIndex(w =>
                w.Name.Equals(bankName, StringComparison.OrdinalIgnoreCase));
            if (projectBankIndex < 0)
                throw new XactFormatException(
                    $"{Path.GetFileName(sb.Path)}: sound {snd.Index} references wave bank " +
                    $"'{bankName}', which is not part of this project");
            var wb = _waveBanks[projectBankIndex];
            string entryName = snd.WaveIndex < wb.Entries.Count
                ? wb.EntryName(snd.WaveIndex)
                : $"{bankName}_{snd.WaveIndex:D4}";

            s.Append("\r\n    Sound\r\n    {\r\n");
            s.Append($"        Name = {names[snd.Index]};\r\n");
            s.Append($"        Volume = {VolumeByteToXap(snd.VolumeByte).ToString(CultureInfo.InvariantCulture)};\r\n");
            s.Append($"        Pitch = {snd.Pitch.ToString(CultureInfo.InvariantCulture)};\r\n");
            s.Append($"        Priority = {snd.Priority};\r\n\r\n");
            s.Append("        Category Entry\r\n        {\r\n");
            s.Append($"            Name = {_xgs.Categories[snd.Category]};\r\n");
            s.Append("        }\r\n\r\n");
            s.Append("        Track\r\n        {\r\n");
            s.Append("            Volume = 0;\r\n\r\n");
            s.Append("            Play Wave Event\r\n            {\r\n");
            s.Append("                Break Loop = 0;\r\n");
            s.Append("                Use Speaker Position = 0;\r\n");
            s.Append("                Use Center Speaker = 1;\r\n");
            s.Append("                New Speaker Position On Loop = 1;\r\n");
            s.Append("                Speaker Position Angle = 0.000000;\r\n");
            s.Append("                Speaer Position Arc = 0.000000;\r\n\r\n");
            s.Append("                Event Header\r\n                {\r\n");
            s.Append("                    Timestamp = 0;\r\n");
            s.Append("                    Relative = 0;\r\n");
            s.Append("                    Random Recurrence = 0;\r\n");
            s.Append("                    Random Offset = 0;\r\n");
            s.Append("                }\r\n\r\n");
            s.Append("                Wave Entry\r\n                {\r\n");
            s.Append($"                    Bank Name = {bankName};\r\n");
            s.Append($"                    Bank Index = {projectBankIndex};\r\n");
            s.Append($"                    Entry Name = {entryName};\r\n");
            s.Append($"                    Entry Index = {snd.WaveIndex};\r\n");
            s.Append("                    Weight = 255;\r\n");
            s.Append("                    Weight Min = 0;\r\n");
            s.Append("                }\r\n");
            s.Append("            }\r\n        }\r\n    }\r\n");
        }

        foreach (var cue in sb.Cues)
        {
            s.Append("\r\n    Cue\r\n    {\r\n");
            s.Append($"        Name = {cue.Name};\r\n\r\n");
            s.Append("        Variation\r\n        {\r\n");
            s.Append("            Variation Type = 3;\r\n");
            s.Append("            Variation Table Type = 1;\r\n");
            s.Append("            New Variation on Loop = 0;\r\n");
            s.Append("        }\r\n");

            if (cue.IsComplex)
            {
                int behavior = BehaviorFromInstanceFlags(cue.InstanceFlags, cue.Name);
                s.Append("\r\n        Instance Limit\r\n        {\r\n");
                s.Append($"            Max Instances = {cue.InstanceLimit};\r\n");
                s.Append($"            Behavior = {behavior};\r\n\r\n");
                s.Append("            Crossfade\r\n            {\r\n");
                s.Append($"                Fade In = {cue.FadeIn};\r\n");
                s.Append($"                Fade Out = {cue.FadeOut};\r\n");
                s.Append("                Crossfade Type = 0;\r\n");
                s.Append("            }\r\n        }\r\n");
            }

            if (cue.Variation != null)
            {
                foreach (var e in cue.Variation.Entries)
                {
                    s.Append("\r\n        Sound Entry\r\n        {\r\n");
                    s.Append($"            Name = {names[e.SoundIndex]};\r\n");
                    s.Append($"            Index = {e.SoundIndex};\r\n");
                    s.Append($"            Weight Min = {e.WeightMin};\r\n");
                    s.Append($"            Weight Max = {e.WeightMax};\r\n");
                    s.Append("        }\r\n");
                }
            }
            else
            {
                s.Append("\r\n        Sound Entry\r\n        {\r\n");
                s.Append($"            Name = {names[cue.SoundIndex]};\r\n");
                s.Append($"            Index = {cue.SoundIndex};\r\n");
                s.Append("            Weight Min = 0;\r\n");
                s.Append("            Weight Max = 255;\r\n");
                s.Append("        }\r\n");
            }
            s.Append("    }\r\n");
        }
        s.Append("}\r\n");
    }
}
