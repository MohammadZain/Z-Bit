# Releasing Zainypix

The Velopack release workflow runs only when a `vMAJOR.MINOR.PATCH` tag is pushed.
It tests the app, publishes a self-contained Windows build, packages it with Velopack,
and creates or updates the corresponding GitHub Release. Pushing ordinary commits does
not create a release.

To publish a release:

1. Set the `<Version>` in `Zainypix.csproj` to the release version.
2. Commit and push that change to `main`.
3. Push a matching tag, for example `v1.0.2`.
4. Download `Zainypix-win-Setup.exe` from that GitHub Release to install the app.

Velopack-installed copies check the latest stable GitHub release when Zainypix opens
and through the **Check for Updates** action. The updater reads the release feed from
the public latest-release download URL instead of the rate-limited GitHub API. When an update is found, Zainypix asks before
downloading, shows download/install progress, then applies the update and restarts.

The package identity changed from Z-Bit to Zainypix. Existing Z-Bit installations
do not update in place; install Zainypix separately. Existing project files and
keyboard shortcut backups keep their `.zbit` and `.zbitkeys` formats.
