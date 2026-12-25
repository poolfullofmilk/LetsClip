# FFmpeg

LetsClip ships its own slim FFmpeg beside itself and never looks on `PATH` or downloads anything at runtime.

| | |
|---|---|
| Source | The release tarball `ffmpeg-9.0.2.tar.xz` (SHA-256 `8c3850283eb25fa026482078a04051e0be17347b09ef81a0849bec15a96e002e`) plus the five patches here, MSYS2 MINGW64 GCC 16.2.0, x264 0.165.r3222.b35605a, dav1d 1.5.5, libvpl 2.17.0, opus 1.6.1, zlib 1.4, AMF headers 1.5.3, NVENC headers 13.0.19.0 |
| Licence | GPL v2 or later (`--enable-gpl`, includes libx264), text in `LICENSE.txt` |
| Build | `Build-FFmpeg.ps1`, shared libraries with every dependency linked in, 29 MB unpacked, 11.5 MB zipped |
| Release | `ffmpeg.zip` on [FFmpeg](https://github.com/poolfullofmilk/LetsClip/releases/tag/ffmpeg), the one pre-release tagged `ffmpeg`, **never deleted**: `Get-FFmpeg.ps1` and CI fetch it, and `releases/latest` skips it. A rebuild replaces it in place, so older commits no longer fetch theirs |
| SHA-256 | `f2b96f32d9bf9adaabde2cd3749bf437ef2f8021edf597530eb6ebc2ea9017a6` |

The binaries are not in git: `Get-FFmpeg.ps1` fetches the zip, refuses another hash, deletes the previous build's files and unpacks it here. `RequireFFmpeg` fails a build without them, or with another `avfilter-12.dll`, the library all five patches are in.

| Patch | Why |
|---|---|
| `scale_d3d11.patch` | Single textures instead of an array of 10, which AMD and Intel refuse for an encoder; BT.709 studio range; one Lanczos-2 pass wherever the picture is scaled or turned (`transpose=`, `width` and `height` being the turned size) |
| `ddagrab_pace.patch` | A 1 ms timer, since sleeps in steps of 15.6 ms made 80 frames of 120 and spaced 60 unevenly |
| `ddagrab_reopen.patch` | A monitor capture lost to a display change opens again and repeats its last frame meanwhile, instead of ending |
| `gfxcapture_lanczos.patch` | `scale_mode=lanczos` for window capture, its reach growing with the shrink |
| `gfxcapture_still.patch` | A window that stands still has its last picture sent again ten times a second, stamped 50 ms behind the clock |

## What The Build Keeps

- Capture: `gfxcapture` (windows), `ddagrab` (monitors), `setpts`, the `lavfi` device for the encoder tests' `testsrc2`
- Converting: `scale_d3d11` on AMD and NVIDIA, `hwmap` and `vpp_qsv` on Intel, `hwdownload`, `scale` and `transpose` on the CPU where those fail
- Encoding: `h264` and `hevc` in `_amf`, `_nvenc` and `_qsv`, `libx264`, `aac`, `libopus`, `mjpeg`, every bitstream filter (`h264_metadata` writes the BT.709 colours)
- Decoding, so clips from other recorders play, cut and copy: H.264, HEVC, AV1 (dav1d), VP8, VP9, MPEG-4, MPEG-2, AAC, MP3, Opus, Vorbis, FLAC, AC-3, E-AC-3, ALAC, PCM
- Every native filter, among them `highpass`, `speechnorm`, `afftdn`, `sidechaingate`, `alimiter`, `pan`, `amix`, `asplit` and the waveform's `amultiply`
- `mov`, `mp4`, `mpegts`, `segment`, `ogg`, `image2` for every picture, raw `f32le`, `null`, the `file` and `pipe` protocols, `ffprobe` with JSON

## A New Build

All of it, before anything ships. Use `-frames:v` runs so no AMF process is killed, and wait 10 s after any kill.

1. Set `$version` and the tarball's SHA-256 in `Build-FFmpeg.ps1` (and the MSYS2 installer's if it moves).
2. `powershell -ExecutionPolicy Bypass -File LetsClip.Desktop/FFmpeg/Build-FFmpeg.ps1` fetches MSYS2 and the source, both pinned, into `%LocalAppData%\LetsClip-FFmpeg-Build`, applies every `.patch` here and prints the zip's SHA-256. The DLL imports it prints must name only Windows' and FFmpeg's own. `--ld=g++` and `-static-libstdc++` are for libvpl's C++; `pacman -Rdd mingw-w64-x86_64-ffmpeg mingw-w64-x86_64-ffms2` keeps MSYS2's static `libavutil.a` out; decoders keep `wrapped_avframe` and `pcm_f64le`; the muxer is `pcm_f32le`, not `f32le`.
3. A patch that no longer applies: drop it if stock FFmpeg now does without it (the checks below).
4. Run every command form LetsClip uses, each under `timeout 120`: encoder tests (`h264_amf`, `hevc_amf`, `libx264`), monitor capture on both routes and `gfxcapture`, audio from 2, 5 and 8 channel `f32le` pipes, the remux from two `mpegts` pipes with track names and dispositions, the packet probe, thumbnail, strip and waveform, the lossless cut and a crop, a one track copy, `ebur128`, copies with each encoder and both x264 passes, an Opus sound, the microphone chain.
5. `gh release upload ffmpeg ffmpeg.zip --clobber`, wait until the download hashes like the local zip (about a minute), pin the hash here and in `Get-FFmpeg.ps1` and that of `avfilter-12.dll` in `LetsClip.Desktop.csproj`, fetch into a scratch copy and compare, check `releases/latest` still names the app's release, then update this file and `THIRD-PARTY-NOTICES.txt`. If the pre-release is gone: `gh release create ffmpeg ffmpeg.zip --prerelease --title FFmpeg --notes "LetsClip's own slim FFmpeg 9.0.2 build. Get-FFmpeg.ps1 fetches it and checks its SHA-256."`.

| Check | How | Today, 9.0.2 | If it changes |
|---|---|---|---|
| `scale_d3d11` | `-init_hw_device d3d11va=cap:0 -filter_hw_device cap -f lavfi -i ddagrab=output_idx=0:framerate=30:draw_mouse=0 -vf scale_d3d11=width=1280:height=720:format=nv12 -c:v h264_amf -frames:v 30 -f null -`, also via `hwdownload` | Stock fails with `80070057` on AMD and Intel; patched 65 dB from the CPU's conversion; untested on Intel and NVIDIA | Drop that part, measure colour, keep the Lanczos pass |
| Lanczos and turning | `testsrc2` through `hwupload` and `scale_d3d11` against `transpose` and `scale` on the CPU, `psnr` | 43 to 53 dB in luma scaled, 78 to 80 dB at the same size, 15 dB turned the wrong way | Drop it once stock scales as well |
| `ddagrab`'s pace | Numbered moving content at 60, 120 and 165 FPS on a 165 Hz monitor | Stock 60, 82 and 104 pictures, off by 4.6 ms; patched 60, 120 and 165, off by 2.0 ms | Drop the patch if stock keeps pace |
| `ddagrab` on a display change | The second monitor's rate switched with `ChangeDisplaySettingsEx`, undone after 5 s; it blinks, so ask the owner first | Stock ends with `887a0026`; patched reopens in 2 to 5 ms, one held frame | Drop the patch if stock recovers |
| `gfxcapture`'s bicubic | Against bilinear, `psnr` | Byte for byte the same | Would give Lanczos quality at GPU cost |
| A still window | Its harness (`Docs/Measure.md`) | Stock sends nothing until the window draws; patched a picture every 100 to 133 ms | Drop the patch if stock repeats it |
| `-itsoffset` on raw audio | A 20 ms beep against a flash | Ignored on `f32le`, so `-output_ts_offset`; 11 to 54 ms after the flash | Keep it unless the offset moves |
| The index in front | `-moov_size` on a save and a cut, the boxes walked | `ftyp`, `moov`, `free`, `mdat`; too small a room ends the run with -22 and the second try takes `+faststart` | Keep the second try |
| The lossless cut | Frames carrying their number, counted and hashed | Frame exact through the edit list | Check `ClipLibrary.CopyRangeAsync` |
| Quick Sync | Segments must close each second on Intel; time its first encoder test | Needs `-forced_idr 1`; 6 to 9 s once, hidden by the launch warm up | Drop only if segments still close |
| Capture cost | 1080p60 for 30 s | `Docs/Measure.md`, Baselines | A few points more wants a reason |
| Windows on the GPU alone | `gfxcapture` into `vpp_amf` or `h264_amf` | `error 10` and `error 18` | A new route; measure against Lanczos |
| The encoder's device on a window | AMF at `-loglevel verbose` | With `d3d11va=spare`, AMF makes its own; sharing crashed AMD's driver on a resize | Keep the spare device |

Measured on AMD and not used: `hwmap` from `d3d11va` to `vulkan`, `d3d12va` or `amf` fails; `h264_mf` fails on `ddagrab` frames; `vsrc_amf` is monitors and AMD only, tops out at 200 FPS, starts with 0.6 to 0.8 s of nothing and drops frames at 120 and 144; `gfxcapture=hmonitor=` nearly freezes on a game in true exclusive full screen (8 pictures in 2 s). On the CPU route 240 FPS at 1440p is limited by the readback, about 3.5 GB/s.

## RNNoise

`Voice/rnnoise.dll` (1.5 MB, BSD 3-Clause) is RNNoise 0.2's release tarball with its built in model, made by `Build-RNNoise.ps1` with the compiler `Build-FFmpeg.ps1` fetched, the same bytes every time (SHA-256 `c2f41be09d8f92741de4f7cbbc41f2eb141fab6268687a5c2fd99b80d41968ed`). It is in git, small and renewed once in years. A new version: its number and the tarball's hash in the script, then the Noise Cancellation harness (`Docs/Measure.md`).
