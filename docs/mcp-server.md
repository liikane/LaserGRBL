# LaserGRBL MCP-server

Windowsi paigaldaja lisab kohaliku stdio MCP-serveri asukohta `%LOCALAPPDATA%\Programs\LaserGRBL Device Profiles\MCP\LaserGRBL.Mcp.exe`. See kasutab sama G-koodi parserit, profiile ja eksportijat kui graafiline programm.

MCP-kliendis määra käivitatavaks failiks see `.exe` ja transpordiks **stdio**. Server ei vaja võrgupesa. Näide kliendi seadistusest:

```json
{
  "mcpServers": {
    "lasergrbl": {
      "command": "C:\\Users\\lauri\\AppData\\Local\\Programs\\LaserGRBL Device Profiles\\MCP\\LaserGRBL.Mcp.exe"
    }
  }
}
```

Tööriistad on `list_profiles`, `inspect_gcode`, `export_gcode` ja `generate_test_pattern`. Sisendiks on GRBL G-koodi fail, mille LaserGRBL-i pildi- või SVG-muundur saab tavalise salvestusega luua. `sourceMax` on lähtefaili maksimaalne S-väärtus. `export_gcode` kirjutab ainult uue faili ja kontrollib enne kirjutamist võimsust, liikumist ja tööala. `generate_test_pattern` kasutab samu kalibreerimismustreid kui graafiline programm. `pattern` väärtused on `100 mm ruler`, `Power and speed matrix`, `Fine and thick lines`, `Calibration squares`.

SD-kaardile kirjutamiseks kasuta LaserGRBL-i nuppu **Tühjenda ja salvesta KAART**, kus kasutaja valib eemaldatava kaardi. MCP-server ei käivita laserit ega saada G-koodi jadaporti.
