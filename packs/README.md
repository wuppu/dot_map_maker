# packs/

Sprite packs go here (not included in the repository).

The generator expects a folder like `packs/lakeside_village_8dir/` with:

- `buildings/<name>/<angle>.png` and `vegetation/<name>/<angle>.png`
- 64×64 transparent PNGs drawn in 2×2 pixel blocks (so 32×32 native), angles `000 045 090 135 180 225 270 315`
- foot pivot at (32, 46) in the 64×64 cell, light from the upper left
- window/door pixels in the colour `#302E29` (used for the night lights)

Names used by the generator:

- buildings: `central_keep`, `island_tower`, `cottage_front`, `cottage_angled`, `warehouse`, `sawmill_repaired`, `sawmill_damaged`, `coastal_outbuilding`
- vegetation: `tree_dark_green`, `tree_teal`, `tree_gold`, `tree_small_ochre`, `dead_tree`

Pass another folder with `-Pack <path>`.
