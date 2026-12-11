# LetsClip, On Every FFmpeg Update

`LetsClip.Desktop/FFmpeg/Build-FFmpeg.ps1` builds LetsClip's own FFmpeg in MSYS2 with only what the app runs, applies every `.patch` beside it (stale ones in the work folder deleted first) and zips it as `ffmpeg.zip`, the only asset of the pre-release tagged `ffmpeg`, replaced in place by each rebuild. `Get-FFmpeg.ps1` downloads it, checks its SHA-256 and deletes the previous build's files first. Run everything below whenever the build changes, before anything ships. Use `-frames:v` runs so no AMF process is killed, and wait 10 s after any kill. Part of `CLAUDE.md`, its rules bind the same way.

## Making A New Build

1. Set the new source tarball and SHA-256 in `Build-FFmpeg.ps1` (and the MSYS2 installer's if it moves); the zip and its folder are always `ffmpeg`.
2. Run it (`powershell -ExecutionPolicy Bypass -File LetsClip.Desktop/FFmpeg/Build-FFmpeg.ps1`); the DLL imports it prints must name only Windows' and FFmpeg's own. `--ld=g++` and `-static-libstdc++` are for libvpl's C++; `pacman -Rdd mingw-w64-x86_64-ffmpeg mingw-w64-x86_64-ffms2` keeps MSYS2's static `libavutil.a` out; decoders keep `wrapped_avframe` and `pcm_f64le`, the muxer is `pcm_f32le`, not `f32le`; all filters, parsers and bitstream filters are built.
3. A patch that no longer applies: drop it if stock FFmpeg now does without it (see the checks).
4. Run every command form LetsClip uses, each under `timeout 120`: encoder tests (`h264_amf`, `hevc_amf`, `libx264`); monitor capture on both routes and `gfxcapture`; audio from 2, 5 and 8 channel `f32le` pipes; the remux from two `mpegts` pipes with track names and dispositions; the packet probe; thumbnail, strip and the waveform's `aeval`; the lossless cut and a crop; a one track copy; `ebur128`; exports with each encoder and both x264 passes; a sound only Opus export; the microphone chain.
5. `gh release upload ffmpeg ffmpeg.zip --clobber`, wait until the download hashes like the local zip (about a minute), pin the hash in `Get-FFmpeg.ps1`, fetch into a scratch copy and compare, check `releases/latest` still names the app's release, then update `LetsClip.Desktop/FFmpeg/README.md` and `THIRD-PARTY-NOTICES.txt`. If the release is gone: `gh release create ffmpeg ffmpeg.zip --prerelease --title FFmpeg --notes "LetsClip's own slim FFmpeg 9.0.2 build. Get-FFmpeg.ps1 fetches it and checks its SHA-256."`.

The current zip still holds `wav`, the `png` decoder, `image2`, `png_pipe` and `concat` from removed features; the next rebuild leaves them out.

## Checks

| Check | How | Today, 9.0.2 | If It Changes |
|---|---|---|---|
| `scale_d3d11` | `-init_hw_device d3d11va=cap:0 -filter_hw_device cap -f lavfi -i ddagrab=output_idx=0:framerate=30:draw_mouse=0 -vf scale_d3d11=width=1280:height=720:format=nv12 -c:v h264_amf -frames:v 30 -f null -`, also via `hwdownload` and alone | Stock fails with `80070057` on AMD and Intel (a texture array pool of 10); the patch makes single textures and BT.709 limited range, 65 dB from the CPU's conversion; untested on Intel and NVIDIA | If stock runs, drop the patch and measure colour; the downscale stays Lanczos (`Docs/Capture.md`) |
| `gfxcapture`'s bicubic | Bilinear against bicubic with `psnr` | Byte for byte the same | Would give Lanczos quality at GPU cost |
| A still window | Save after 10 s and 40 s | The save joins the open segment after 1.5 s (`flush_packets=1`) | Simplify only if segments close by themselves |
| `-itsoffset` on raw audio | A 20 ms beep against a flash | Ignored on `f32le`, so `-output_ts_offset`; 11 to 54 ms after the flash | Keep it unless the offset moves |
| The lossless cut | Frames carrying their number, counted and hashed | `-ss` before `-i` with `-c copy` is frame exact through the edit list | Check `ClipLibrary.CopyRangeAsync` |
| Quick Sync keyframes | Segments must close each second on Intel | Needs `-forced_idr 1` | Drop only if segments still close |
| Quick Sync's first use | Time the encoder test after an update | 6 to 9 s once, hidden by the launch warm up | Nothing |
| Size and files | The hash, `FFmpeg.HoldFiles`, the FFmpeg README | 29 MB, `avcodec` 14.9 MB; the exe 107 MB, unpacked about 233 MB | Update them and `Docs/Release.md` |
| Capture cost | `Docs/Verify.md`, 1080p60, 30 s | Monitor 59% of a core, window 32% (7800X3D, AMF, CPU route); 1440p on the GPU route 15.6% | A few points more wants a reason |
| `arnndn` | 200 runs on raw `f32le` | Segfaults in 2 to 10%; left out | Once clean, the `sh` model and a 0.003 gate gain 8.5 dB (`Docs/Capture.md`) |
| `vpp_amf` on BGRA D3D11 | `gfxcapture` into `vpp_amf` or `h264_amf` | `error 10` and `error 18` | A GPU path for windows; measure against Lanczos |
| The encoder's device on a window | AMF at `-loglevel verbose` | With `d3d11va=spare`, AMF makes its own device; sharing crashed AMD's driver (`Docs/Behaviour.md`) | Keep the spare device |
| AMD's runtime lines | AMF's standard error | onnxruntime's lines first; the reader skips lines not starting with `[` | Nothing |
| `ddagrab` on a display change | Switch the second monitor's refresh rate (`Docs/Verify.md`) | Stock ends with `887a0026`; `ddagrab_reopen.patch` reopens in 2 to 5 ms, one held frame | Drop the patch if stock recovers |
