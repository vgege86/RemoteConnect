# Code signing policy

*[En español, más abajo](#política-de-firma-de-código).*

**Status:** the releases published so far are not signed. RemoteConnect intends to apply to the SignPath Foundation programme for open
source projects. This policy applies to every signed release from the moment the project is accepted:

> Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org)

## What is signed

- Only the Windows installer and executable published in this repository's [releases](https://github.com/vgege86/RemoteConnect/releases).
- They are built from the source code in this repository by [GitHub Actions](.github/workflows/build.yml), never on a personal computer.
- Their product name is RemoteConnect and their version is the one of the release.
- The bundled libraries are open source; their licences are in `THIRD-PARTY-NOTICES.txt`, inside each download. They are not signed as if they were ours.

## Team roles

- Committers and reviewers: [vgege86](https://github.com/vgege86)
- Approvers: [vgege86](https://github.com/vgege86)

Changes proposed by anyone else are reviewed by a reviewer before they are merged. An approver approves each release by hand before it is
signed. Every member uses multi-factor authentication on GitHub and SignPath.

## Privacy policy

RemoteConnect has no servers of its own, no accounts, no advertising and no usage statistics. It uses the network only for this:

- **The servers you add:** it connects when you open them, and checks from time to time whether they respond (this can be turned off in
  «Opciones…»). Scheduled commands, if you create any, run at the interval you choose.
- **Update check:** each time it starts, it asks GitHub for the number of the latest version. It sends no data about you, your computer
  or your connections beyond what any web request carries, such as your IP address; see the
  [GitHub privacy statement](https://docs.github.com/site-policy/privacy-policies/github-privacy-statement). It downloads nothing by itself.
- **Backup and synchronisation:** off by default. They write encrypted files to the folder you choose; if that folder belongs to a cloud
  service, its own policy applies.

Everything else stays on your computer. Uninstalling removes the program and keeps your connections; the
[README](README.md#dónde-se-guardan-los-datos) says where they are, so that you can delete them.

## Reporting a problem

If a signed file does something it should not, or you think it was not built here, open an
[issue](https://github.com/vgege86/RemoteConnect/issues).

---

# Política de firma de código

**Estado:** las versiones publicadas hasta ahora no están firmadas. RemoteConnect quiere solicitar el programa de SignPath Foundation para
proyectos de código abierto. Esta política vale para todas las versiones firmadas desde que se acepte el proyecto. La firma gratuita la
ofrece [SignPath.io](https://about.signpath.io), con un certificado de [SignPath Foundation](https://signpath.org): ese será el nombre que enseñe Windows.

- **Qué se firma:** solo el instalador y el ejecutable de Windows que se publican en este repositorio, compilados por GitHub Actions desde este
  código. Las bibliotecas incluidas no se firman como si fueran nuestras.
- **Quién:** [vgege86](https://github.com/vgege86) escribe y revisa los cambios, revisa los que propongan otros y aprueba a mano cada versión
  que se firma, con verificación en dos pasos en GitHub y en SignPath.
- **Privacidad:** no hay servidores propios, ni cuentas, ni publicidad, ni estadísticas de uso. La aplicación solo usa la red para conectar con tus servidores y
  ver si responden, para preguntar a GitHub al abrirse cuál es la última versión (sin enviar datos tuyos, aparte de los de cualquier
  petición web, como la dirección IP) y, si los activas, para la copia de seguridad y la sincronización, que escriben ficheros cifrados en
  la carpeta que elijas.
- **Problemas:** si un fichero firmado hace algo que no debería, [avisa aquí](https://github.com/vgege86/RemoteConnect/issues).
