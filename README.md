# xactdec — decompiler for built XACT content

Takes a built XACT global settings file (`.xgs`) and reconstructs a buildable
XACT project (`.xap`) together with the wave files it references.

Sound banks (`.xsb`) and wave banks (`.xwb`) are picked up from the directory
holding the `.xgs`, and all of them are written into a single project — the way
an XACT project normally holds one set of global settings alongside its banks.

## Usage

```
xactdec <global-settings.xgs> [-o <outdir>] [--waves pcm|native|both] [-q]
```

| option | meaning |
|---|---|
| `-o`, `--out` | output directory (default: `<name>_decompiled` next to the input) |
| `--waves pcm` | decode to 16-bit PCM (default) — this is what the XACT builder accepts |
| `--waves native` | write the stored payload unchanged; bit-exact, so MS-ADPCM stays ADPCM |
| `--waves both` | write both, the untouched one as `<name>.native.wav` |
| `-q`, `--quiet` | print only the resulting project path |

Output layout:

```
<outdir>/
    <name>.xap
    waves/<wave bank name>/<entry name>.wav
```

Exit codes: `0` success, `2` input not found, `3` no banks found beside the
`.xgs`, `4` content uses a construct this tool does not decode, `5` malformed
input.

## Rebuilding

Use the XACT build tool from the DirectX SDK (June 2010):

```
XactBld3.exe /WINDOWS /F <name>.xap <outdir>
```

If you drive it from a POSIX-style shell on Windows, invoke it through
`cmd`/PowerShell instead: shells such as Git Bash rewrite `/WINDOWS`-style
switches into filesystem paths, and the build then fails with a misleading
"The system cannot find the file specified".

## What has been verified

Correctness here is demonstrated by rebuilding, not asserted. The XACT builder
is deterministic apart from a 7-byte build timestamp recording when the build
ran, which is confirmed by rebuilding the SDK's own sample project and getting
the shipped banks back byte for byte apart from that field. That makes a
decompiler provable: decompile, rebuild, compare bytes.

Against a shipped title's audio content — 4 wave banks, 4 sound banks, 273
waves, 288 sounds, 231 cues, decompiled into one project and rebuilt:

* every sound bank came back **byte-identical** to the original
* the global settings file came back **byte-identical**

with the build timestamp as the only difference in each file.

The MS-ADPCM decoder was checked against ffmpeg's `adpcm_ms` decoder over 260
waves; all of them produced byte-identical PCM.

## Format notes

Wave bank structures follow the official DirectX SDK header `xact3wb.h`
(`WAVEBANKHEADER` / `WAVEBANKDATA` / `WAVEBANKENTRY` /
`WAVEBANKMINIWAVEFORMAT`). Two encodings are not documented there and were
measured against the real builder rather than assumed:

* **Sound volume** is stored in a single byte on a logarithmic scale: the stored
  value halves every 1200 hundredths of a dB, with 0 dB stored as 180. The
  encoding is lossy, so decompilation emits the volume at the centre of the
  interval that maps back to the same byte.
* **Cue instance-limit behaviour** (0–4, as documented for the project format)
  occupies bits 3–5 of the stored instance-flags byte.

The kind of a variation table is carried in bits 3–5 of the table's flags and
matches the documented `Variation Table Type` values.

Parsing is strict where it can be: sound records are walked using their own
size field, and a bank is rejected unless the walk lands exactly on the start of
the following region.

## Limits

**Wave banks cannot be rebuilt byte-identically when the source is compressed.**
The builder rejects MS-ADPCM input, and the original uncompressed PCM no longer
exists, so re-encoding a decoded signal cannot reproduce the original bitstream.
Use `--waves native` to preserve the stored audio exactly.

A rebuilt bank is also larger than a compressed original: getting the builder to
re-apply ADPCM compression through a compression preset did not work — the
preset is accepted without complaint, but the bank still builds as PCM. The
cause has not been established.

**Names are not fully recoverable.** Wave entry names are optional and are
absent from many banks, and sound records never carry a name in the binary at
all. Both are synthesised, preferring the name of the cue that references them.

The following are **not** decoded. They are reported as errors rather than
approximated, so a partial or invented project is never produced:

* sounds carrying track and event data
* cue transition tables
* variation tables other than the Sound type (Wave, Clip, Interactive, CompactWave)
* compact wave banks (`WAVEBANK_FLAGS_COMPACT`)
* XMA and xWMA payloads
* RPC curves and DSP effect presets

## Build

```
dotnet build
```

Targets .NET 9.

## License

MIT — see [LICENSE](LICENSE).

The licence covers this tool only. Content produced by running it is derived
from whatever input files you feed in, and carries whatever rights already
apply to them.
