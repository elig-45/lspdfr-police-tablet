# Native LSPDFR agency emblems

The native C# vehicle catalogue reads `TextureDictionary` and `TextureName` from the base LSPDFR `agency.xml` and XML files under `lspdfr/data/custom`. A custom definition for an existing agency takes precedence when it supplies both texture fields.

When an agency has no verified local export, the catalogue schedules extraction on a background worker. It first checks `scaleform_generic.rpf` in the active update archive, then searches an existing local RAGE texture index for the exact dictionary and texture pair. It does not build a whole-game index. The packaged RAGE CLI is used only as a read-only archive reader; exports, the exact-match manifest, and temporary files are stored under `%LOCALAPPDATA%\LSPDFRMobileCommand\data`.

An exported emblem is accepted only when the manifest belongs to the current game path, names the exact LSPDFR dictionary and texture, and points to a valid WebP file. The 25 versioned `data/garage-emblems` assets remain the fallback. No logo import is required. If no exact texture is found, the fallback stays visible and a warning is written to the tablet log.

The extractor skips archive access while OpenIV is in edit mode. It is not run on the GTA/RPH game thread and never writes to the GTA V directory. Build verification currently uses the available RPH SDK archive; its file version must match the installed RPH runtime before claiming in-game compatibility.
