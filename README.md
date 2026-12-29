# Earned Legends

Eleven custom roguelike classes for [Stolen Realm](https://store.steampowered.com/app/1330000/), each with its own built-in fortune. They unlock once you have beaten difficulty 6 on your own save.

This is the source for the Thunderstore package `IMGMods-Earned_Legends` 1.0.0.

## What is in here

| Path | What |
|---|---|
| `classes.json` | The eleven classes: stats, skills, gear and unlock |
| `plugin/` | Source of `SignatureFortunes.dll` 1.1.0, the BepInEx plugin that gives each class its built-in fortune |
| `package/` | README, changelog, manifest, icon and third-party licence that ship in the zip |
| `build_package.py` | Puts the zip together |

## What the plugin does

It applies one of the game's own fortune effects to a character made from one of these classes, and shows it on the class tile. It patches five game methods with Harmony. It has no network code. The only files it writes are its BepInEx config and `SignatureFortunes-list.txt`, a list of fortune names, in the BepInEx config folder.

## Building

1. Build the plugin with the .NET SDK 8. It needs your own copy of the game and BepInEx 5; no game files are included here.
   `dotnet build plugin -c Release -p:ManagedDir="<game>/Stolen Realm_Data/Managed" -p:CoreDir="<profile>/BepInEx/core"`
2. Download [Roguelike Classes Mod 0.5.1](https://github.com/BFiveAlive/stolen-realm-mods/releases/tag/v0.6.6) and unzip it.
3. `python build_package.py <RoguelikeClassesMod folder> <SignatureFortunes.dll>`

## Credits

- **Roguelike Classes Mod 0.5.1 by BFiveAlive** loads the classes. The package includes its DLL unmodified, under its MIT licence (`package/LICENSE-RoguelikeClassesMod.txt`). Its `classes.default.json` ships with the eleven classes added. Source: https://github.com/BFiveAlive/stolen-realm-mods
- The plugin code was written by AI (Claude), and the classes were designed with its help.

## Licence

MIT, see [LICENSE](LICENSE).
