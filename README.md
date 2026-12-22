# MapForge

Converts Uncrashed maps into custom maps for The Zone FPV. It has two tabs:

- **Installed**: the maps you subscribed to in Steam, and Uncrashed's own
- **Workshop**: search every map on Uncrashed's Workshop and convert it directly, without subscribing or logging in. The download is deleted once the map is converted.

You need Windows and Uncrashed's files. A Workshop map only says which of the game's objects go where; the models and textures come from the game. It is found by itself when installed through Steam. A copy of its `Uncrashed\Content\Paks` folder also works: choose it in Settings. Nothing in Uncrashed is modified.

## Use

Run `MapForge.exe`, pick a map and press Convert. You get a view of the map from above:

- drag to move, scroll to zoom
- **Keep area** keeps only what you draw around, **Remove area** takes it out
- click something to find its texture, then replace it with your own image
- the blue dot is where you will start

| Option | What it does |
| --- | --- |
| Quality | Texture size and amount of detail |
| Decals | Graffiti, signs and markings stuck onto walls and floors |
| Scenery | What the base level of a Workshop map already had: buildings, trees, hills |
| Race gates | The gates and flags of a map's race, off by default |
| Remove vegetation | Leaves out trees and bushes |
| Remove vegetation collision | Keeps them, but you fly through |

Press Convert again and the map goes into The Zone's `custom_maps` folder, or any other folder you choose. Maps you already have are never touched: if the name is taken, the new one becomes `my_map_2`.

# If a game isn't found, set its folder in Settings. (you can use any version of the game you want, pirated one will work fine, but if you can please buy the game)

## Don't upload converted maps

The textures and models belong to Uncrashed. If you upload a converted map to The Zone, it may be removed and you may be banned from uploading maps.

## Limits

- Lighting isn't converted. The Zone lights the map itself.
- Big maps stay big. If one runs badly, removing plants and cutting away what you don't fly helps more than Low quality.
- Objects are kept or removed whole. Only the ground is cut along the edges of an area.
- An Uncrashed update can break the conversion until MapForge is updated.
- A Steam update can break the Workshop search until MapForge is updated. Pasting a map's link still works.

## Build

With the .NET 10 SDK:

```
dotnet publish src/MapForge.App -o publish
```

- `src/MapForge.Core` reads Uncrashed's files and writes the `.glb` and `manifest.json` The Zone loads
- `src/MapForge.App` is the interface, made with Avalonia
- `src/MapForge.Cli` does the same from a terminal

```
mapforge
mapforge search <words>
mapforge convert <id> [folder] [--low|--high] [--no-decals] [--no-scenery] [--no-vegetation] [--fly-through] [--gates]
```

Without arguments it lists the installed maps and their ids. `convert` also takes the id of any Workshop map.

## Credits

Based on [map-forge](https://github.com/goodluckNito/The-Zone-FPV-mods/tree/main/map-forge) by Nito. Uncrashed files are read with [CUE4Parse](https://github.com/FabianFG/CUE4Parse), and Workshop maps are downloaded with [SteamKit](https://github.com/SteamRE/SteamKit).
