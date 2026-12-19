# FFmpeg

LetsClip ships its own slim FFmpeg build beside itself and never looks on `PATH` or downloads anything at runtime.

| | |
|---|---|
| Version | FFmpeg 9.0.2, the release tarball `ffmpeg-9.0.2.tar.xz` (SHA-256 `8c3850283eb25fa026482078a04051e0be17347b09ef81a0849bec15a96e002e`) |
| Build | `Build-FFmpeg.ps1` in this folder, MSYS2 MINGW64 with GCC, shared libraries with every dependency linked in |
| Patches | `scale_d3d11.patch`: single textures instead of an array of 10, which AMD and Intel refuse for an encoder, BT.709 studio range output, and one Lanczos-2 shader pass wherever the picture is scaled or turned (`transpose=`, `width` and `height` being the turned size); `ddagrab_pace.patch`: a timer of 1 ms, since sleeps in steps of 15.6 ms made 80 frames of 120 and spaced 60 unevenly; `gfxcapture_lanczos.patch`: a `lanczos` scale mode for window capture, a Lanczos-2 shader whose reach grows with the shrink; `gfxcapture_still.patch`: a window that stands still has its last picture sent again ten times a second, stamped 50 ms behind the clock; `ddagrab_reopen.patch`: a monitor capture whose Desktop Duplication is lost to a display change (a dock, another monitor switched off or on, a secure desktop) opens it again and repeats its last frame meanwhile, instead of ending |
| Release | [FFmpeg](https://github.com/poolfullofmilk/LetsClip/releases/tag/ffmpeg), the one pre-release tagged `ffmpeg`, which the update check never sees |
| Asset | `ffmpeg.zip` |
| SHA-256 | `f2b96f32d9bf9adaabde2cd3749bf437ef2f8021edf597530eb6ebc2ea9017a6` |
| Size | 29 MB unpacked (`avcodec` 14.9 MB), 11.5 MB zipped, against 181 MB for the BtbN build it replaced |
| Licence | GPL v2 or later (`--enable-gpl`, includes libx264), text in `LICENSE.txt` |
| Source | FFmpeg 9.0.2 plus the five patches, MSYS2 MINGW64 GCC 16.2.0, x264 0.165.r3222.b35605a, dav1d 1.5.5, libvpl 2.17.0, opus 1.6.1, zlib 1.4, AMF headers 1.5.3, NVENC headers 13.0.19.0 |

Only `ffmpeg.exe`, `ffprobe.exe`, their DLLs and `LICENSE.txt` are kept. The binaries are not in git: run `Get-FFmpeg.ps1` once after cloning, which downloads the asset above, refuses it unless the SHA-256 matches, deletes the previous build's files and unpacks it here. A build without these files fails with a message saying so, and one with an older build's files fails on the hash of `avfilter-12.dll`, the library all five patches are in (`RequireFFmpeg`): run `Get-FFmpeg.ps1` again.

The pre-release is never deleted, since `Get-FFmpeg.ps1` and CI download it, and `releases/latest` skips it. A rebuild replaces its `ffmpeg.zip` in place and pins the new SHA-256, so older commits no longer fetch theirs.

## What The Build Keeps

- Capture: `gfxcapture` (Windows Graphics Capture, game and app windows, sized with its patched Lanczos), `ddagrab` (Desktop Duplication, monitors), `setpts` for the media clock, the `lavfi` device for the encoder tests' `testsrc2`
- Converting: `scale_d3d11` on AMD and NVIDIA, or `hwmap` and `vpp_qsv` on Intel, and `hwdownload`, `scale` with Lanczos and `transpose` on the CPU where those fail
- Encoding: `h264_amf`, `hevc_amf`, `h264_nvenc`, `hevc_nvenc`, `h264_qsv`, `hevc_qsv` and `libx264`, `aac`, `libopus` for sound only exports, `mjpeg` for pictures, every bitstream filter (`h264_metadata` writes the BT.709 colour description)
- Decoding: H.264, HEVC, AV1 (dav1d), VP8, VP9, MPEG-4, MPEG-2, AAC, MP3, Opus, Vorbis, FLAC, AC-3, E-AC-3, ALAC and PCM, so clips copied in from other recorders still play, cut and export
- Every native filter, among them the microphone's `highpass` and `speechnorm`, voice chat's `afftdn` and `sidechaingate`, `alimiter`, `pan`, `amix` and `asplit`, and `aeval` for the timeline's sound
- Files: `mov` and `mp4`, `mpegts`, `segment`, `ogg`, raw `f32le`, `null`, the `file` and `pipe` protocols
- Probing: `ffprobe` JSON output, and packet times where `Mp4Index` cannot read them from the file's own index

## Making A New Build

Run all of it whenever the build changes, before anything ships. Use `-frames:v` runs so no AMF process is killed, and wait 10 s after any kill, since AMF can hang at init after one.

1. Set `$version` and the tarball's SHA-256 in `Build-FFmpeg.ps1` (and the MSYS2 installer's if it moves); the zip and its folder are always `ffmpeg`.
2. Run `powershell -ExecutionPolicy Bypass -File LetsClip.Desktop/FFmpeg/Build-FFmpeg.ps1`. It fetches MSYS2 and the source, both pinned, into `%LocalAppData%\LetsClip-FFmpeg-Build`, applies every `.patch` here (stale ones in the work folder deleted first) and prints the zip's SHA-256. The DLL imports it prints must name only Windows' and FFmpeg's own. `--ld=g++` and `-static-libstdc++` are for libvpl's C++; `pacman -Rdd mingw-w64-x86_64-ffmpeg mingw-w64-x86_64-ffms2` keeps MSYS2's static `libavutil.a` out; decoders keep `wrapped_avframe` and `pcm_f64le`, the muxer is `pcm_f32le`, not `f32le`.
3. A patch that no longer applies: drop it if stock FFmpeg now does without it (see the checks).
4. Run every command form LetsClip uses, each under `timeout 120`: encoder tests (`h264_amf`, `hevc_amf`, `libx264`); monitor capture on both routes and `gfxcapture`; audio from 2, 5 and 8 channel `f32le` pipes; the remux from two `mpegts` pipes with track names and dispositions; the packet probe; thumbnail, strip and the waveform's `aeval`; the lossless cut and a crop; a one track copy; `ebur128`; exports with each encoder and both x264 passes; a sound only Opus export; the microphone chain.
5. `gh release upload ffmpeg ffmpeg.zip --clobber`, wait until the download hashes like the local zip (about a minute), pin the hash here and in `Get-FFmpeg.ps1` and that of `avfilter-12.dll` in `LetsClip.Desktop.csproj`, fetch into a scratch copy and compare, check `releases/latest` still names the app's release, then update this file and `THIRD-PARTY-NOTICES.txt`. If the pre-release is gone: `gh release create ffmpeg ffmpeg.zip --prerelease --title FFmpeg --notes "LetsClip's own slim FFmpeg 9.0.2 build. Get-FFmpeg.ps1 fetches it and checks its SHA-256."`.

Not used, measured on AMD with 9.0.2: AMF takes no D3D11 BGRA and `vpp_amf` no D3D11 input; `hwmap` from `d3d11va` to `vulkan`, `d3d12va` or `amf` fails; `h264_mf` fails on `ddagrab` frames. AMD's `vsrc_amf` is monitors and AMD only, tops out at 200 FPS, starts with 0.6 to 0.8 s of nothing and drops frames at 120 and 144. `gfxcapture=hmonitor=` for a scaled or turned monitor nearly freezes on a game in true exclusive full screen (8 pictures in 2 s), which `ddagrab` records. On the CPU route 240 FPS at 1440p is limited by the GPU readback, about 3.5 GB/s.

## RNNoise

`Voice/rnnoise.dll` (1.5 MB, BSD 3-Clause) is the release tarball of RNNoise 0.2 with its built in model, made by `Build-RNNoise.ps1` with the compiler `Build-FFmpeg.ps1` fetched, the same bytes every time (SHA-256 `c2f41be09d8f92741de4f7cbbc41f2eb141fab6268687a5c2fd99b80d41968ed`). It is in git beside the voice model, small and renewed once in years, so nothing has to fetch or check it. A new version: its number and the tarball's hash in the script, then the noise harness (`Docs/Verify.md`).

## Checks

| Check | How | Today, 9.0.2 | If It Changes |
|---|---|---|---|
| `scale_d3d11` | `-init_hw_device d3d11va=cap:0 -filter_hw_device cap -f lavfi -i ddagrab=output_idx=0:framerate=30:draw_mouse=0 -vf scale_d3d11=width=1280:height=720:format=nv12 -c:v h264_amf -frames:v 30 -f null -`, also via `hwdownload` and alone | Stock fails with `80070057` on AMD and Intel (a texture array pool of 10); the patch makes single textures and BT.709 limited range, 65 dB from the CPU's conversion; untested on Intel and NVIDIA | If stock runs, drop that part and measure colour; the Lanczos pass stays |
| The Lanczos and turning pass | `testsrc2` through `hwupload` and `scale_d3d11` against `transpose` and `scale` on the CPU, `psnr` | All four turns 43 to 53 dB in luma when scaled, 78 to 80 dB at the same size, 15 dB turned the wrong way on purpose | Drop it once stock scales as well |
| `ddagrab`'s pace | Moving content with a frame number in it, captured at 60, 120 and 165 FPS on a 165 Hz monitor | Stock 60, 82 and 104 pictures a second, 60 FPS off by 4.6 ms from even motion; with `ddagrab_pace.patch` 60, 120 and 165, off by 2.0 ms | Drop the patch if stock keeps pace |
| `gfxcapture`'s bicubic | Bilinear against bicubic with `psnr` | Byte for byte the same | Would give Lanczos quality at GPU cost |
| A still window | The still window harness (`Docs/Verify.md`) | Stock sends nothing until the window draws, so no segment closes and `q` is never heard; with `gfxcapture_still.patch` a picture every 100 to 133 ms | Drop the patch if stock repeats a still picture |
| `-itsoffset` on raw audio | A 20 ms beep against a flash | Ignored on `f32le`, so `-output_ts_offset`; 11 to 54 ms after the flash | Keep it unless the offset moves |
| The index in front | `-moov_size` on a save and a cut, the boxes walked | `ftyp`, `moov`, `free`, `mdat`; too small a room ends the run with -22, and the second try takes `+faststart` | Keep the second try |
| The lossless cut | Frames carrying their number, counted and hashed | `-ss` before `-i` with `-c copy` is frame exact through the edit list | Check `ClipLibrary.CopyRangeAsync` |
| Quick Sync keyframes | Segments must close each second on Intel | Needs `-forced_idr 1` | Drop only if segments still close |
| Quick Sync's first use | Time the encoder test after an update | 6 to 9 s once, hidden by the launch warm up | Nothing |
| Size and files | The hash, `FFmpeg.HoldFiles`, this file | 29 MB; the exe 107 MB, unpacked about 233 MB | Update them and `CLAUDE.md` |
| Capture cost | 1080p60 for 30 s (`Docs/Verify.md`) | Monitor 59% of a core, window 32% (7800X3D, AMF, CPU route); 1440p on the GPU route 15.6% | A few points more wants a reason |
| `vpp_amf` on BGRA D3D11 | `gfxcapture` into `vpp_amf` or `h264_amf` | `error 10` and `error 18` | A GPU path for windows; measure against Lanczos |
| The encoder's device on a window | AMF at `-loglevel verbose` | With `d3d11va=spare`, AMF makes its own device; sharing crashed AMD's driver on a resize | Keep the spare device |
| AMD's runtime lines | AMF's standard error | onnxruntime's lines first; the reader skips lines not starting with `[` | Nothing |
| `ddagrab` on a display change | Switch the second monitor's refresh rate with `ChangeDisplaySettingsEx` (flags 0), undone after 5 s with a null mode; it blinks that monitor, so ask the owner first | Stock ends with `887a0026`; `ddagrab_reopen.patch` reopens in 2 to 5 ms, one held frame | Drop the patch if stock recovers |
