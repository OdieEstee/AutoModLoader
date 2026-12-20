# AutoModLoader

A Puck plugin that hot-reloads the mod you're working on. You list your mod's built DLL in a config file. Whenever that DLL is rebuilt, the loader disables the old version and enables the new one, so you don't have to restart the game.

## Releases
Find the full .dll release at https://github.com/OdieEstee/AutoModLoader/tree/main/bin/Debug/netstandard2.1 

## Manual Install

1. Build this project with `dotnet build`.
2. Start Puck and enable AutoModLoader. On the first run it creates:

   `<Puck game folder>/config/AutoModLoader/AutoModLoader.json`

   It finds the game folder from the running game, so this works on any install. If the game folder isn't writable, it uses Unity's per-user data folder instead. The game log shows the exact path, in a line starting with `[AutoModLoader] Config file:`.

## Use

Edit `AutoModLoader.json` while the game is running. Changes are picked up automatically.

```json
{
    "DllPaths": [
        "C:/Users/you/Desktop/Puck/Mods/MyPuckMod/bin/Debug/netstandard2.1/MyPuckMod.dll"
    ],
    "AutoReload": true,
    "ReloadKey": "F5",
    "PollIntervalSeconds": 0.5,
    "SettleSeconds": 0.75
}
```

- **Paths:** use forward slashes `/` or doubled backslashes `\\`. A single `\` is invalid JSON.
- **The dev mod must NOT also be in the game's Plugins folder.** If it is, the loader refuses to load it, because it would run twice. Remove it from there and turn off any post-build copy into Plugins.
- **When a DLL counts as changed:** the loader treats a DLL as changed when it's deleted and re-added, or overwritten. It waits until the file has stopped changing for `SettleSeconds`, then loads it. While the file is missing (mid-build), the old version keeps running.
- **ReloadKey:** forces a reload of the config and every DLL. Use a Unity Input System key name, or `""` to turn it off.
- **No file locking:** the loader reads the DLL into memory, so your build can always overwrite it.

## Writing a mod that hot-reloads cleanly

Every reload calls your old `OnDisable()` and then the new `OnEnable()`. In `OnDisable`, undo everything `OnEnable` did:

- `harmony.UnpatchSelf()` to remove your Harmony patches.
- `Object.Destroy(...)` on any GameObject you created.
- Unsubscribe from game events and remove network message handlers.

If you skip this, you'll get duplicate patches and objects after each reload.

## Limits

- .NET/Mono can't unload an assembly. Each reload leaves the old, inactive code in memory until the game closes. That's fine for development, but restart now and then.
- This is for development only. Ship your finished mod the normal way.
- For multiplayer, every player and the server need the same version. Don't hot-reload on a public server.
