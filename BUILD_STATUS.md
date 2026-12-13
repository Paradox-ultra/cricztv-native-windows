# Build status and release policy

The GitHub Actions workflow produces a **Windows x64 preview artifact** from the current WPF starter shell. It does not imply that the reconstructed product is feature-complete or equivalent to the Android application.

## Current state
- Native WPF preview shell: source committed.
- APK reverse engineering: preliminary static string/ZIP inspection only.
- Backend/authentication/catalog integration: not implemented.
- Media playback integration: not implemented.
- Installer (.msi): not generated.
- Full CricZTV feature parity: not achieved.

## Get the preview build
Open the repository's Actions tab, select **Windows x64 build**, and download the artifact named **CricZTV-Windows-x64-Preview** after a successful run.

Do not distribute it as a final CricZTV release. It is a UI preview only.

## MSI packaging
A release MSI should only be authored after application functionality and dependencies are verified. Use WiX Toolset or another trusted Windows installer tool and sign the installer before public distribution.
