# packs/

Sprite packs go here (not included in the repository).

The generator expects a folder like `packs/lakeside_village_8dir/` with:

- `buildings/<name>/<angle>.png`, `vegetation/<name>/<angle>.png` and `lamps/<name>_off/<angle>.png` + `lamps/<name>_on/<angle>.png`
- 64×64 transparent PNGs drawn in 2×2 pixel blocks (so 32×32 native), angles `000 045 090 135 180 225 270 315`
- foot pivot at (32, 46) in the 64×64 cell, light from the upper left
- window/door pixels in the colour `#302E29` (used for the night lights)
- a lamp's ON sprite differs from its OFF one only at the glass: those pixels light up at night (the OFF sprite is drawn)

Names used by the generator:

- buildings: `central_keep`, `island_tower`, `cottage_front`, `cottage_angled`, `warehouse`, `sawmill_repaired`, `sawmill_damaged` (no longer used), `coastal_outbuilding`
- special buildings (random layout), four designs per family:
  - inn: `thatched_inn`, `lvx_thatched_inn_low_eaves`, `lvx_thatched_inn_crosswing`, `lvx_thatched_inn_loft`
  - smithy: `village_smithy`, `lvx_village_smithy_forge_wing`, `lvx_village_smithy_courtyard`, `lvx_village_smithy_high_flue`
  - chapel: `stone_bell_chapel`, `lvx_stone_bell_chapel_spire`, `lvx_stone_bell_chapel_bell_wall`, `lvx_stone_bell_chapel_apse_parapet`
  - boathouse: `lakeside_boathouse`, `lvx_lakeside_boathouse_jetty`, `lvx_lakeside_boathouse_slipway`, `lvx_lakeside_boathouse_loft_annex`
- castle (every map, the manor's place): `castle_back` and `castle_front` (`000.png` only, 106x70 and 106x32 in 2x2 blocks; bigger than a cell, so each stands on its bottom row's middle; cut from the user's split castle)
- mine (random layout): `mine_entrance` (`000.png` only: always drawn facing the camera; its opening `#252725` is lit at night)
- lamps (random layout): `lvx_lamp_timber`, `lvx_lamp_stone_column`, `lvx_lamp_ornate_iron`, `lvx_lamp_twin_lantern` (each `_off` and `_on`)
- vegetation: `tree_dark_green`, `tree_teal`, `tree_gold`, `tree_small_ochre` (`dead_tree` is no longer used)

The "New Assets" pack ships its building and lamp frames as `<name>/<name>_<angle>.png` and
`lamp_posts/<name>/<name>_<state>_<angle>.png`; copy them into the folders above as `<angle>.png`.

The variants and the timber lamp come from the V2 pack (`Lakeside_Village_New_Variations_and_Lamp_Posts_V2.zip`, simplified texture, small 4x6 px timber post); the four base designs from a simplified 8-direction atlas the user sent (512x256, rows inn / boathouse / smithy / chapel, columns 000..315), sliced into `<angle>.png`.

Pass another folder with `-Pack <path>`.
