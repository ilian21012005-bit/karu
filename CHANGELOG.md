# Changelog

Toutes les modifications notables de **Karu** sont documentées dans ce fichier.
Le format s’inspire de [Keep a Changelog](https://keepachangelog.com/fr/1.1.0/) et le projet suit le versioning sémantique.

## [Unreleased]

## [1.2.0] - 2026-12-25

### Sécurité & CI (PR #1 + durcissement OSS / supply-chain)
- Migration des appels FFmpeg vers `ProcessStartInfo.ArgumentList` et durcissement des garde-fous de chemins et d’URLs.
- Correction d’un deadlock dans `AudioCaptureService` et sécurisation de l’échappement lors de l’ouverture dans l’Explorateur.
- Ajout du workflow CI GitHub Actions (`.github/workflows/ci.yml`) et exécution de `dotnet test` avant la génération de l’installateur dans `release.yml`.
- Ajout des fichiers open source (`LICENSE` MIT, `NOTICE.md`, `SECURITY.md`, `CONTRIBUTING.md`, `CHANGELOG.md`) et de `.github/dependabot.yml`.
- Épinglage par SHA complet des GitHub Actions dans `ci.yml` et `release.yml`, avec `permissions: contents: read` par défaut et `persist-credentials: false`.
- Vérification SHA-256 fail-closed des téléchargements dans `tools/download-ffmpeg.ps1` (via `checksums.sha256` BtbN ou `-ExpectedSha256`) et `tools/build-installer.ps1` (`-InnoSetupSha256`, hash officiel Inno Setup 6.7.3 vérifié via l’API GitHub Release).
- Suppression du suivi Git des artefacts internes/personnels (`.cursor/`, `BRIEF-POUR-IA.md`, `docs/superpowers/`) et mise à jour de `.gitignore`.
- Copie robuste de tous les fichiers `COPYING*` et `LICENSE*` de FFmpeg dans `src/Karu.App/Karu.App.csproj` et mise à jour de `installer/Karu.iss` (`LicenseFile=..\LICENSE`).

### Refactorisation, Tests & Documentation (PR #15)
- Découpage de `MainWindow` en fichiers partiels, enrichissement des tests unitaires `Karu.Core`, ajout de la couverture de code en CI et d’un schéma SVG d’architecture.

### Dépendances & Compatibilité
- Mise à jour de `NAudio` de `2.2.1` vers `2.4.0` et adaptation de `AudioCaptureService.CreateBuffer` pour utiliser `BufferLength` aligné sur `BlockAlign` (`BufferDuration` étant devenu en lecture seule en NAudio 2.4.0).
- Mise à jour de `LibVLCSharp` et `LibVLCSharp.WinForms` (`3.6.6` → `3.10.2`), `VideoLAN.LibVLC.Windows` (`3.0.20` → `3.0.24`), `xunit` (`2.5.3` → `2.9.3`), `xunit.runner.visualstudio` (`2.5.3` → `4.0.2`), `Microsoft.NET.Test.Sdk` (`17.8.0` → `18.13.0`), `coverlet.collector` (`6.0.0` → `10.1.1`) et des GitHub Actions (`actions/checkout` `4.2.2` → `7.0.1`, `actions/setup-dotnet` `4.3.1` → `6.1.0`, `actions/upload-artifact` `4.6.2` → `7.0.2`, `softprops/action-gh-release` `2.6.2` → `3.1.0`).
- Alignement des versions (`src/Karu.App/Karu.App.csproj`, `src/Karu.Core/Karu.Core.csproj`, `installer/Karu.iss`, `tools/build-installer.ps1`) sur `1.2.0`.

## [1.1.4] - 2026-10-15

### Corrigé
- Arrêt non bloquant des processus FFmpeg de capture et de génération de miniatures à la fermeture de l’application.
- Alignement des versions (`installer/Karu.iss`, `src/Karu.Core/Karu.Core.csproj`, `src/Karu.App/Karu.App.csproj`, `tools/build-installer.ps1`, `.github/ISSUE_TEMPLATE/bug_report.yml`) sur `1.1.4`.

### Modifié (entre `v1.1.3` et `v1.1.4`)
- Refonte du HUD de la bibliothèque (barre supérieure, hero défilant, grille de clips).
- Réglages réorganisés en deux colonnes avec infobulles d’aide pour chaque option.
- Amélioration de l’UX utilisateur (statuts plus clairs, notices NVENC, checksums SHA-256 dans les releases et modèles d’issues GitHub).

## [1.1.3] - 2026-10-15

### Ajouté / Modifié
- Remplacement de `MediaElement` par LibVLC pour la lecture audio/vidéo des clips.
- Améliorations UX pour la première exécution et la bibliothèque locale.

## [1.1.2] - 2026-10-09

### Modifié
- Démarrage du replay buffer dès que le processus Valorant est actif, avec OCR limité au focus.

## [1.1.1] - 2026-10-09

### Corrigé
- Maintien du replay buffer lors des alt-tab (OCR activé uniquement lorsque Valorant est au premier plan).

## [1.1.0] - 2026-10-09

### Ajouté / Modifié
- Renommage du projet de `ClipBuffer` en `Karu`.
- Interface de bibliothèque, navigation précédent/suivant dans la vue détaillée, glisser-déposer et menu contextuel « Déplacer vers ».
- Thèmes de couleur et barres de défilement fines au survol.
- Améliorations de la détection OCR killfeed (séries de kills, faux positifs, noms longs) et fenêtrage des highlights.
- Déclenchement conditionné au focus Valorant.

## [1.0.0] - 2026-10-09

### Ajouté
- Première release publique avec installateur Windows Inno Setup.
- Capture replay buffer NVIDIA NVENC, bibliothèque de clips et auto-clips killfeed.

[Unreleased]: https://github.com/ilian21012005-bit/karu/compare/v1.2.0...HEAD
[1.2.0]: https://github.com/ilian21012005-bit/karu/compare/v1.1.4...v1.2.0
[1.1.4]: https://github.com/ilian21012005-bit/karu/compare/v1.1.3...v1.1.4
[1.1.3]: https://github.com/ilian21012005-bit/karu/compare/v1.1.2...v1.1.3
[1.1.2]: https://github.com/ilian21012005-bit/karu/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/ilian21012005-bit/karu/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/ilian21012005-bit/karu/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/ilian21012005-bit/karu/releases/tag/v1.0.0
