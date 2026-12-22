# MapForge

Converts Uncrashed maps into custom maps for The Zone FPV. It works with Uncrashed's own maps and with the ones you subscribed to on the Workshop.

You need Windows and Uncrashed installed through Steam. Nothing in Uncrashed is modified.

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
| Remove vegetation | Leaves out trees and bushes |
| Remove vegetation collision | Keeps them, but you fly through |

Press Convert again and the map goes into The Zone's `custom_maps` folder, or any other folder you choose. Maps you already have are never touched: if the name is taken, the new one becomes `my_map_2`.

If a game isn't found, set its folder in Settings.

## Don't upload converted maps

The textures and models belong to Uncrashed. If you upload a converted map to The Zone, it may be removed and you may be banned from uploading maps.

## Limits

- Lighting isn't converted. The Zone lights the map itself.
- Big maps stay big. If one runs badly, removing plants and cutting away what you don't fly helps more than Low quality.
- Objects are kept or removed whole. Only the ground is cut along the edges of an area.
- An Uncrashed update can break the conversion until MapForge is updated.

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
mapforge convert <id> [folder] [--low|--high] [--no-decals] [--no-scenery] [--no-vegetation] [--fly-through]
```

Without arguments it lists the maps and their ids.

## Credits

Based on [map-forge](https://github.com/goodluckNito/The-Zone-FPV-mods/tree/main/map-forge) by Nito. Uncrashed files are read with [CUE4Parse](https://github.com/FabianFG/CUE4Parse).
