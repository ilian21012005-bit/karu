# Politique de sécurité

## Versions prises en charge

| Version | Prise en charge |
| --- | --- |
| `1.1.x` | Oui |
| `< 1.1` | Non |

## Signaler une vulnérabilité

Ne publiez **pas** de vulnérabilité de sécurité dans une issue publique GitHub.

Merci d’utiliser de préférence les **GitHub Security Advisories** privées du dépôt :
<https://github.com/ilian21012005-bit/karu/security/advisories/new>

Si le formulaire privé n’est pas disponible, ouvrez une issue minimale demandant un canal de contact privé **sans** inclure de détails techniques exploitables, de logs privés ni de preuves de concept publiques.

Informations utiles à fournir en privé :
- version exacte de Karu et de Windows ;
- impact estimé et conditions de reproduction ;
- étapes de reproduction ou correctif proposé, si disponible.

## Périmètre et garanties locales

- Karu fonctionne en local (aucun compte, aucune télémétrie, pas d’envoi des clips vers un serveur distant).
- La capture repose sur Desktop Duplication (`ddagrab`) et les raccourcis sur `RegisterHotKey`, sans injection dans le processus du jeu.
- Ne partagez jamais vos clips vidéo, votre `%AppData%\Karu\config.json` ni un `%LocalAppData%\Karu\log.txt` non anonymisé dans un ticket public.

## Intégrité des installateurs

Les releases GitHub publient un fichier `Karu-Setup-x.y.z.exe.sha256` à côté de l’installateur. Comparez toujours l’empreinte SHA-256 avant exécution (voir le `README.md`).

L’installateur n’est actuellement pas signé Authenticode : la vérification SHA-256 contrôle l’intégrité du fichier par rapport à la release publiée, mais ne constitue pas une signature d’éditeur.
