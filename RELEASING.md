# Releasing Z-Bit

The Velopack release workflow runs only when a `vMAJOR.MINOR.PATCH` tag is pushed.
It tests the app, publishes a self-contained Windows build, packages it with Velopack,
and creates or updates the corresponding GitHub Release. Pushing ordinary commits does
not create a release.

To publish a release:

1. Set the `<Version>` in `Z-Bit.csproj` to the release version.
2. Commit and push that change to `main`.
3. Push a matching tag, for example `v1.0.1`.
4. Download `Zbit.PixelEditor-win-Setup.exe` from that GitHub Release to install the app.

Velopack-installed copies check stable GitHub Releases when Z-Bit opens and through
the **Check for Updates** action. When an update is found, Z-Bit asks before
downloading, shows download/install progress, then applies the update and restarts.
