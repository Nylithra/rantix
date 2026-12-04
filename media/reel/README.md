# Tanıtım reels'i

`../rantix-reel.mp4` bu klasördeki dosyalardan üretildi (1080×1920, 30 fps, 32 sn).

- `reel.html`: animasyon; `render(t)` sahneyi t saniyesine göre çizer.
- `music.py`: özgün müzik (120 BPM, numpy ile sentez): `python3 music.py music.wav`
- `render.js`: Playwright ile kareleri alıp ffmpeg'e verir: `node render.js` → `video.mp4`
- `shots.js`: önizleme kareleri: `node shots.js klasor 3.2 12.8`

Birleştirme:

```bash
ffmpeg -i video.mp4 -i music.wav -filter_complex "[1:a]atrim=0:32,loudnorm=I=-14:TP=-1.5:LRA=7,afade=t=out:st=30.8:d=1.2[a]" -map 0:v -map "[a]" -c:v copy -c:a aac -b:a 192k -movflags +faststart -shortest rantix-reel.mp4
```
