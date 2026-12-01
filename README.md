# Folder Mover

A small Windows app that moves a folder somewhere else and leaves a **symbolic link** at the original location, so programs that expect the folder in its old place keep working.

Typical use: freeing up space on `C:` by moving a large folder (game data, caches, SDKs, etc.) to another drive without breaking the apps that use it.

## Usage

1. Run `FolderMover.exe` (it will prompt for Administrator rights, which Windows requires to create directory symlinks).
2. **Source folder** — the folder you want to move, e.g. `C:\Games\BigGame`.
3. **Destination parent folder** — where it should go, e.g. `D:\Games`. The folder is moved *into* this location, keeping its name (`D:\Games\BigGame`).
4. Check the preview, then click **Move Folder & Create Symbolic Link**.

When it finishes, `C:\Games\BigGame` is a symlink pointing to `D:\Games\BigGame`.

If the destination already exists and isn't empty, you'll be asked whether to:
- **Merge** — keep the destination's copy of any file that exists in both, or
- **Replace** — overwrite those files with the source's copy.

### Safety

- Moves on the same drive use a direct rename (instant).
- Moves across drives copy every file first. The original folder is deleted **only if every file copied successfully**. If any file fails (locked, access denied, etc.), the original is left untouched and the failures are listed.
- Close any programs using the folder before moving it.

## Building

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download) (or newer) on Windows.

```sh
dotnet build -c Release
```

To produce a single self-contained executable:

```sh
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## Limitations

- Junctions or symlinks *inside* the folder are followed and copied as regular folders during a cross-drive move.
- The symlink is absolute, so if the destination drive letter changes the link will break.

## License

[GPL v3](LICENSE)
