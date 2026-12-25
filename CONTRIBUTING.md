# Contribuer à Karu

Merci de votre intérêt pour Karu !

## Prérequis

- **.NET 8 SDK**
- **Windows 10/11 (64 bits)** pour compiler et exécuter `Karu.App` (WPF / WinForms)
- `Karu.Core` et `Karu.Tests` ciblent `net8.0` et peuvent être compilés et testés sous Windows, Linux ou macOS.
- **Inno Setup 6** uniquement si vous construisez l’installateur Windows localement.

## Compiler et tester

```powershell
# Télécharger FFmpeg (binaire BtbN vérifié par SHA-256)
powershell -File tools/download-ffmpeg.ps1

# Exécuter les tests unitaires
dotnet test tests/Karu.Tests/Karu.Tests.csproj -c Release

# Compiler la solution (Windows)
dotnet build Karu.sln -c Release
```

## Règles de contribution

1. Créez une branche dédiée depuis `main` et ouvrez une **Pull Request** (pas de push direct sur `main`).
2. Gardez des changements ciblés et ajoutez ou mettez à jour des tests unitaires dans `tests/Karu.Tests` lorsque vous modifiez `Karu.Core`.
3. **Sécurité & hygiène** :
   - Utilisez `ProcessStartInfo.ArgumentList` pour lancer FFmpeg ou tout sous-processus (pas de concaténation de chaîne shell non échappée).
   - Ne committez aucun secret, binaire généré, log, clip vidéo ni chemin local personnel.
   - Ne contournez pas la vérification SHA-256 dans `tools/download-ffmpeg.ps1` ou `tools/build-installer.ps1`.
4. Assurez-vous que les workflows CI passent sur votre PR.

## Licences

En contribuant au code source de Karu, vous acceptez que vos contributions soient distribuées sous licence **MIT** (voir [`LICENSE`](LICENSE)). Les binaires tiers comme FFmpeg restent soumis à leur propre licence (voir [`NOTICE.md`](NOTICE.md)).
