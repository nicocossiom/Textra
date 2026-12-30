# Textra

Textra is a desktop editor for writing and publishing documents with Markdown, images, tables and diagrams. Open a local folder or connect to a Git repository.

## Development

Install the .NET 10 SDK and Git. The Avalonia desktop app targets Windows, macOS and Linux.

The editor needs a sibling checkout of Tessera in ../tessera. Set the TesseraRoot environment variable to its absolute path for other layouts. PDF export uses Typst. The tools/get-typst.ps1 script downloads the Windows executable. On macOS and Linux, install Typst on PATH or set TEXTRA_TYPST to the executable path.

    dotnet build Textra.slnx
    dotnet run --project src/Textra.App
    dotnet test --project tests/Textra.Engine.Tests
    dotnet run --project tests/Textra.App.HeadlessTests -- --start-screen

## Desktop packages

Run these commands from the repository root with Python 3 and the .NET 10 SDK.

    python3 tools/package-desktop.py linux-x64 osx-arm64 osx-x64
    dotnet publish src/Textra.App -c Release -r win-x64 --self-contained -o publish/win-x64

The packages include the .NET runtime. Git and Typst are separate tools.

- On Linux x64, extract publish/Textra-linux-x64.tar.gz and run ./Textra/Textra.Desktop from a graphical session with X11 or XWayland. Pass a project directory as the first argument to open it.
- On macOS, extract publish/Textra-osx-arm64.tar.gz for Apple Silicon or publish/Textra-osx-x64.tar.gz for Intel. The archives contain Textra.app. These builds have no Developer ID signature or notarization. macOS may block downloaded builds. Use Command for editor shortcuts and Control+Tab to switch tabs.
- On Windows x64, run publish/win-x64/Textra.Desktop.exe. System spell checking and title-bar drag docking currently require Windows.

## Branches and releases

Start changes from develop and open a pull request back into develop. The required Desktop build check covers compilation and headless startup tests on Windows, Linux and macOS, plus the engine suite on Windows. CI checks out a pinned Tessera revision next to Textra.

To release, merge a passing pull request from develop into main. Only updates to protected main publish a GitHub release. The release tag uses the workflow run number. Each release includes the Windows ZIP, Linux archive and both macOS archives.

## Accounts

GitHub and GitLab.com use browser authorization. To use different public OAuth registrations, set the GitHubClientId and GitLabClientId build properties. Self-managed GitLab servers can use a personal access token with the api scope. This grants broad read and write access within the user's permissions.

Credentials use Windows Credential Manager with a DPAPI fallback, macOS Keychain or Linux Secret Service. Linux requires libsecret and an unlocked keyring. Sessions stay in memory if secure storage is unavailable.