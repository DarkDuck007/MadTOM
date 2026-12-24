# One Studio (2026-12-24)

Image Studio and Document Studio are now one **Studio**. Supersedes `2026-12-24-doc-studio-opencode` for names and paths.

## Done
- [x] Image Studio removed: jobs, quotas, bridge route, `nox-image-tools`, `create_image`/`image_jobs`, AI image generation
- [x] Doc Studio renamed everywhere: `studio_create`/`studio_job`, `studio:` config, `studio.*` quotas, `/v1/studio/jobs`, `nox-studio-tools`, table `studio_jobs`
- [x] Kinds: pdf, pptx, docx, xlsx, image, animation, video, audio, other (`src/media/studio_kinds.py`, mirrored in bridge and tool server)
- [x] Inputs: audio, voice, video and GIFs too; results sent as photo / GIF / video / audio / file
- [x] Tools: `render_html` (Playwright: png/jpg/webp/mp4/gif, frame-exact), `preview` for any file, `read_guide`
- [x] 12 guides (`services/nox-studio-tools/guides/`), read on demand; base prompt 2.4 KB + one line per guide
- [x] VM image packages: playwright, weasyprint, reportlab, xlsxwriter, soundfile, pysubs2, svgwrite, bs4, ebooklib, brotli; imagemagick, sox, webp, qpdf, ghostscript, exiftool, librsvg
- [x] Profile photos: Nox sees all of a person's photos with the active one marked, `photo=N` for one
- [x] MADTOM Studio: proto (`NoxStudioSettings`, same field numbers), Go, Active Jobs label, docs
- [x] Tests; one job through real OpenCode 1.19.0 with a scripted model

Left out: librosa (heavy), pymupdf (pulls onnxruntime).

## Deploy to tp1
1. No Studio job running. Back up `data/nox.db`: the first start renames `doc_jobs` and the `doc.*` quota overrides.
2. `pip install -r requirements.txt` (openpyxl is new).
3. Refresh `/opt/nox-sandbox` and rebuild the VM image (docs/deployment.md); its import gate covers the new packages. Needs a few GB of the 28 GB free.
4. Bridge state moves to `~/.local/state/nox-studio`, where the old Image Studio still has `gemini/` and `sessions/`. Remove or move those and `nox-doc-studio` only after a look and an OK.
5. Restart `agy-openai-bridge` and `noxchat`; update the MADTOM daemon and Studio together (JSON key `doc_gen` is now `studio`).
6. Real jobs with the live model: an image, an animation, a workbook, a PDF.

Old `image_jobs` rows and `image.*` overrides stay in the DB, unused.
