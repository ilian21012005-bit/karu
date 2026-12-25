# Notice de licences tierces — Karu

Le code source propre à **Karu** est distribué sous licence **MIT** (voir [`LICENSE`](LICENSE)).

## FFmpeg (binaire externe)

Les installateurs Windows de Karu redistribuent un binaire précompilé **`ffmpeg.exe`** provenant des builds Windows **GPL** publiés par [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds) (et non du projet Karu).

- FFmpeg est un projet tiers indépendant (<https://ffmpeg.org/>), régi par sa propre licence **GPL**.
- La licence et les mentions spécifiques à FFmpeg se trouvent dans [`third_party/ffmpeg/LICENSE.txt`](third_party/ffmpeg/LICENSE.txt), ainsi que dans les fichiers `COPYING*` / `LICENSE*` fournis par l’archive BtbN et copiés à côté de `ffmpeg.exe` dans le dossier d’installation (`ffmpeg/`).
- En cas de redistribution d’un build compilé contenant `ffmpeg.exe`, vous devez conserver ces fichiers de licence et respecter les obligations GPL applicables (attribution, mise à disposition des sources, etc.).

## Pilotes NVIDIA / NVENC

Karu n’embarque aucun pilote propriétaire NVIDIA ni binaire du SDK NVENC. L’encodage matériel `h264_nvenc` utilise uniquement les pilotes système installés par l’utilisateur.

## Bibliothèques NuGet

Les dépendances .NET sont restaurées depuis NuGet (voir `src/Karu.App/Karu.App.csproj` et `tests/Karu.Tests/Karu.Tests.csproj`), notamment :

- **LibVLCSharp** / **LibVLCSharp.WinForms** / **VideoLAN.LibVLC.Windows** (lecture vidéo/audio locale)
- **NAudio** (capture audio)
