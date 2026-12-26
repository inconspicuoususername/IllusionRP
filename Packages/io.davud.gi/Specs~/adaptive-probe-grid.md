# Adaptive probe grid

| Field | Value |
|---|---|
| Status | Planned, nothing is built |
| Date | 2026-12-26 |
| Related | [PRT](precomputed-radiance-transfer.md) |

PRT probes sit on one uniform grid today, whatever the level looks like. This plan makes the grid finer indoors and leaves out probes where nobody goes.

## Why

With probes 3 m apart, a wall is lit by a single layer of them, and neighbors can differ by a factor of two. Blending between them gives soft square blotches that look like a bad lightmap. They became visible once probes behind walls were left out, because the light leaking through had been evening them out.

Measured in KIY's LevelPrototype, on the light a 40 m long, 7 m high hall wall receives:

| Probe spacing | Average error compared with 0.75 m |
|---|---|
| 3 m | 7.5 % |
| 1.5 m | 2.1 % |

Of the 9,522 probes in that level, 2,791 are indoors, 2,530 are outdoors with something beneath them, and 4,201 have nothing beneath them. That last group holds 30 % of the baked transport.

## The idea

1. **Find the interiors.** The bake already traces a voxel grid of about 0.5 m to find out which probes can be seen from where. Use the same voxels to tell enclosed space from open air.
2. **Refine there.** Interiors and the openings that connect them (doorways, windows) get 1.5 m cells.
3. **Keep the rest coarse.** Outdoors stays at 3 m.
4. **Skip empty space.** No probes where there is nothing beneath them.

Nobody has to place separate indoor and outdoor volumes by hand.

Rough guess for LevelPrototype: about 22,000 indoor probes (2,791 with half the spacing on every axis, so eight times as many) and an asset of 130 to 150 MB instead of 58 MB. That isn't measured.

## Alternatives

- **Probes at the corners of rooms and at doorways.** Corners are where a probe represents its surroundings worst, and probes that aren't on a grid lose the lookup that makes PRT cheap: blend the eight probes around a point, four texture samples per coefficient. Scattered probes need a tetrahedral mesh or a list of probes per voxel. The geometry decides where the grid gets finer instead.
- **1.5 m everywhere.** Eight times the probes and data, much of it in empty space.
- **Smaller bricks** (groups of surfels that send out one color, 4 m wide). With 1 m bricks there was 3.4 times as much transport and almost no improvement.
- **Separate volumes for indoors and outdoors.** Only one volume can be active, and somebody has to place them.

## What has to change

One uniform grid is assumed in all of these:

- `PRTProbeGrid` and probe indices, which are computed from coordinates
- Sectors, which are 4 by 4 probe columns
- The camera cascades and the texture they publish
- The coarser levels in `PRTProbePyramid`
- `PRTVisibilityGrid`, which has a fixed number of voxels per probe cell

## Open questions

- **Lookup.** One option is a coarse table that points to fixed-size blocks of probes, like Unity's Adaptive Probe Volumes. Another is a second, finer grid that only exists where it's needed.
- **Seams.** Light has to blend where fine cells meet coarse ones, without a visible line.
- **Settling time.** Light takes about 20 s to settle after a change today. More probes make that longer unless more sectors are relit per frame.
- **Bright squares at 0.75 m.** A dense test bake of the hall showed small bright patches on the upper part of the wall. Their cause isn't known. They were still there after fixing the steps at sector borders, so find out why before relying on finer cells.
- **Doorways.** Check that a probe never ends up inside a door frame or in the plane of a doorway.
