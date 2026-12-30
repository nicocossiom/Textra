# Textra

Textra is a desktop editor for writing and publishing documents with Markdown, images, tables and diagrams. Open a local folder or connect to a Git repository.

## Development

Install the .NET 10 SDK and Git. The Avalonia desktop project currently targets Windows. The engine and command-line project target .NET 10.

The editor needs a sibling checkout of Tessera in ../tessera. Set the TesseraRoot environment variable to its absolute path for other layouts. PDF export uses Typst. The tools/get-typst.ps1 script downloads the Windows executable.

    dotnet build Textra.slnx
    dotnet run --project src/Textra.App
    dotnet test --project tests/Textra.Engine.Tests
    dotnet run --project tests/Textra.App.HeadlessTests -- --start-screen

## Accounts

GitHub and GitLab.com use browser authorization. To use different public OAuth registrations, set the GitHubClientId and GitLabClientId build properties. Self-managed GitLab servers can use a personal access token with the api scope. This grants broad read and write access within the user's permissions.

Credentials use Windows Credential Manager with a DPAPI fallback, macOS Keychain or Linux Secret Service. Linux requires libsecret and an unlocked keyring. Sessions stay in memory if secure storage is unavailable.