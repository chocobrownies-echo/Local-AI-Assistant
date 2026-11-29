# Logika Terrain & Road Architect — Blitar Raya (EastJavaRacing)

**Tanggal analisa: 2026-11-28/29. Proyek: `C:\Users\NITRO\EastJavaRacing` (Unity 6000.6.7f1).**
Dokumen ini merangkum (1) logika dasar pipeline terrain berbasis script, (2) titik fleksibilitasnya, (3) bagaimana Road Architect (RA) berinteraksi dengan terrain, dan (4) **apa yang "meleset"** — root cause dinding terrain korup raksasa di scene `BlitarRaya_V03`.

---

## 1. Rantai pembuatan terrain (script-generated)

```
DEMNAS tiles (8,3 m)  ──>  prepare_blitar_dem.py  ──>  blitar_raya_heightmap.raw
   (E:\File Download)      6-tile mosaic, crop bbox,       uint16 LE 1025×1025,
                           reproject 1025², flipud         row 0 = SELATAN (Unity)
                                                                        │
                                                                        ▼
                              BlitarRayaV03Builder.cs (Editor menu)
                              heights[y,x] = (v/65535) × 0.75
                              td.size = (13000, 1800, 16000)  <- SIZE_X/Y/Z
                              Terrain di Vector3.zero, pixelError=3
                                                                        │
                                Roads_V3 (RoadPath/RoadBuilder)  ──────┤
                                Rivers, Places, Ocean (y=0.8)          │
                                                                        ▼
                              RoadTerrainCarver.ConformTerrain
                              (stamp ground ke deck − 0,3 m, shoulder 40 m)
```

### 1.1 Konstanta kunci (`Assets/Editor/BlitarRayaV03Builder.cs`)

| Konstanta | Nilai | Arti |
|---|---|---|
| `SIZE_X / SIZE_Z` | 13000 / 16000 m | Bbox 112.040–112.380 E, −8.360–−7.920 S |
| `HEIGHT` (size.y) | **1800 m** | Rentang elevasi; puncak Kelud real 1731 m → masuk |
| `TERRAIN_RELIEF_SCALE` | **0.75** | Pengerahan relief: `norm = (v/65535) × 0.75` |
| `RES` | 1025 | Resolusi heightmap; 1 sel = 12,7 × 15,6 m |
| `heightmapPixelError` | 3 m | Agresif (biar LOD tidak "gantung" di bukit) |

**Konsekuensi skala (penting untuk deteksi korup):** elevasi legitimate maksimum =
`1650 m / 1800 × 0.75 = 0.6875` (normalized). **Setiap sel > ~0.9 pasti korup.**

### 1.2 Konvensi indeks heightmap Unity (VERIFIKASI KONSISTEN)

Seluruh kode — RA (`TerrainModificationUtility.GetTempHeightsCoordinates`), carver custom,
diagnostics — memakai konvensi yang sama:

```
heights[i0, i1]  dengan  i0 berasal dari world Z,  i1 berasal dari world X
```

Ini "terbalik" dari intuisi, dan `RoadTerrainDiagnostics.cs:23-26` menegaskan:
*do not "simplify" it*. Konversi sel → world memakai pembagi `(res − 1)`.

### 1.3 Titik fleksibilitas pipeline (dimana designer bisa "putar knob")

| Knob | Lokasi | Efek |
|---|---|---|
| `HEIGHT` (1800) | V03Builder | Mengubah skala vertical seluruh dunia; deck car & RA ikut (semua baca `size.y`) |
| `TERRAIN_RELIEF_SCALE` (0.75) | V03Builder | Flat/mendaki tanpa regenerate DEM |
| `size.x/z` + bbox lon/lat | V03Builder + `prepare_blitar_dem.py` | Ubah extent peta (2 tempat harus sinkron) |
| `RES` | keduanya | Densitas detail vs GPU |
| `maxGradePercent` per road | `RoadPath` | Maksimal kemiringan deck (clamp di `SampleDeck`) |
| `TerrainMode` Conform/Bridge/Tunnel | `RoadPath` | Bridge/Tunnel sengaja tidak memotong terrain |
| `GroundDrop` 0.3, `Shoulder` 40 | `RoadTerrainCarver` | Kedalaman bed, lebar transisi bahu |
| `Embed` 0.1, `FlatRoad` 8, `BandHalf` 12, `MaxDelta` 20 | `RoadTerrainDiagnostics` | Parameter conform RA-roads |

Fleksibilitas yang **tidak** ada di pipeline: relief per-bbox (seluruh relief satu scale),
dan resolusi yang sama untuk heightmap & detail.

---

## 2. Road Architect: interaksi dengan Terrain

RA (`Assets/RoadArchitect/`) adalah paket pihak ketiga; alurnya:

```
Road.UpdateRoad()
  → Terraforming.CheckAllTerrains()          // pasang komponen RoadTerrain (UID)
  → Terraforming.ProcessRoadTerrainHook1()   // build TempTerrainData per terrain
  → [JOB] TerrainModificationJob             // tulis cell TTD.heights di sekitar road
  → Terraforming.ApplyHeights()              // td.SetHeights(0,0,TTD.heights)  ← SELURUH peta
  → RoadMeshGeometryJob → mesh
  → TerrainHistoryMaker (backup sebelum/sesudah, di-disk "Storage")
```

Fakta arsitektural penting (bukan bug, tapi konsekuensi desain):

1. **`TTD.heights` diinisialisasi dari `GetHeights(0,0,res,res)`** — SALINAN SELURUH
   heightmap saat itu (`Terraforming.cs:209`).
2. **`ApplyHeights` menulis `SetHeights(0,0,TTD.heights)`** — SELURUH heightmap kembali
   (`Terraforming.cs:541`). RA hanya mengubah sel di sekitar road-nya, tapi **menyimpan
   seluruh peta**.

   ⇒ Konsekuensi: *apa pun* yang sudah rusak di heightmap saat road diedit akan
   **disalinkan & disimpan ulang** oleh RA. RA tidak menyembuhkan apa pun di luar
   koridor road-nya.

3. **RA membaca tinggi ground lewat FISIKA** (`RoadUtility.GetTerrain`:
   `OverlapSphere` 10 m, lalu raycast ±1000 m). Jika collider terrain = heightmap korup,
   RA "melihat" dinding raksasa itu sebagai ground.

4. RA menulis normalized `(worldY − terrainPos.y) / terrainSize.y` — benar secara
   definisi; RA sendiri tidak pernah menulis meter ke sel normalized.

---

## 3. Tiga sistem jalan yang HIRARKIS-nya berbeda di scene V03

Ini bukan satu sistem — ada **tiga** yang hidup bersamaan:

| Sistem | Object di scene | Siapa yang "kepemilikan" terrain |
|---|---|---|
| **Road Architect** (paket) | `RoadArchitectSystem1`, `Road1..4`, `Inter1..4` | RA (via `RoadTerrain` + `ApplyHeights`) |
| **EasyRoads3D v3** (paket) | `Blitar Road Network` | `ERTerrain` component |
| **RoadPath/RoadBuilder** (custom) | `Roads_V3` | `RoadTerrainCarver` (stamp) |

Ketiganya **saling tak tahu** satu sama lain. Conform pass diagnostics
(`Road Architect/Conform Terrain to Roads`) hanya membaca `Road` + `RoadIntersection`
(= RA). Carver custom hanya membaca `RoadPath` (custom). EasyRoads jalan sendiri.

**Titik gesekan:** `RoadPath.SampleDeck` memakai `Terrain.activeTerrain`
(fallback `FindFirstObjectByType<Terrain>`). Jika `activeTerrain == null`
(berlaku saat ini, lihat §5.3), ia bisa memilih Terrain **yang salah** dari dua
`Terrain` aktif di scene (keduanya ref ke asset yang sama, tapi satu di
`TerrainCollider` + satu di `Terrain` — lihat §5.3 untuk detail).

---

## 4. "Meleset": root cause dinding terrain korup

### 4.1 Bukti (forensik, 2026-11-28) — dua signature korup

**Signature 1 — "meter di sel", tertangkap `RoadDiagnostics.txt` (28/11 01:36):**

- `Node0: roadY=220.547  terrainY=396817.400` → sel di bawah road menyimpan
  `396817.4 / 1800 = 220.45` — **persis `roadY − Embed(0.1) = 220.447`**.
- `Inter2: signHeight=246.04  terrainUnder=442699.200` →
  `442699.2 / 1800 = 245.94` = **persis `signHeight − 0.1`**.
- Kesimpulan: pada saat itu, sel di bawah road/interseksi berisi **elevasi
  meter mentah** — rumus target conform (`bestH − Embed`, dalam meter) ditulis
  langsung ke `h[ix,iy]` **tanpa** `Clamp01((y−pos.y)/size.y)`. Kode saat ini
  sudah benar (`RoadTerrainDiagnostics.cs:360`); header file mengakui adanya
  "earlier one-shot variants … each regressed a specific case" — salah satu
  varian lama itulah pelakunya.

**Signature 2 — "full-map ×32768", kondisi asset sekarang (28/11 19:52):**

- `BlitarRayaTerrain.asset` (referensi scene V03, GUID `0912e4b5…`):
  **max normalized = 21232** → tinggi dunia = 21232 × 1800 = **38.217.600 m**.
  93,5 % sel > 1.0. Inilah dinding hitam raksasa di screenshot.
- Nilai sel ≈ `RAW_uint16 × 0.375 = (v/65535 × 0.75) × 32768`,
  **R² = 0.997** di seluruh 1.050.625 sel. Faktor 32768 = 2¹⁵.
- Maksimal map sehat = 0.6480 (puncak Kelud, cell 824,991) →
  `0.6480 × 32768 = 21233 ≈ 21232` ✓.
- Sisa 11,9 % sel menyimpang = kantong yang sudah "diperbaiki" oleh conform/RA
  di pita road (nilai kembali ke skala 0..1 di jalur road).
- **7 dari 9 TerrainData asset** di `Assets/Terrain*` berada di skala korup
  (max 4406 → 11196 → 21232) — generasi berulang, bukan satu kejadian.

**Timeline (dari timestamp file):**

```
17/11 21:57–23:26   TerrainData_*.asset pertama muncul (sudah skala korup)
18/11 11:23         blitar_raya_heightmap.raw di-generate (SEHAT)
18/11 11:25         BlitarRayaV03Builder.cs dibuat
19/11 22:32         Backup EasyRoads terrain utama (SEHAT, max 0.648)
27/11               Varian conform lama berjalan (header diagnostics) →
                    signature 1 (meter di sel)
28/11 01:36         RoadDiagnostics.txt mencatat signature 1
28/11 04:49–04:50   TerrainConformBackup.json + scene V03 di-save
28/11 19:52         BlitarRayaTerrain.asset di-save (signature 2, ×32768)
```

### 4.2 Mekanisme yang TERBUKTI

Walaupun writer **asli** (yang pertama menulis meter) tidak ditemukan di kode
saat ini — semua writer yang tersisa sudah benar (lihat §6) — ada **dua
mekanisme yang terkonfirmasi** membuat korup ini bertahan & membesar:

**Mekanisme A — RA mem-`SetHeights` seluruh peta.**
Setiap kali road RA diedit (`Road.UpdateRoad` → `ApplyHeights`), RA
mengambil `GetHeights` (mengambil korup apa adanya) → menyalin seluruh
halaman korup → `SetHeights` → `SaveAssets`. Ini membuat korup **persisten**
dan membuat file `TerrainData_*.asset` baru di `Assets/Terrain/BlitarRaya/`
(tanggal 17–18 Nov, max 4406 → 11196).

**Mekanisme B — `Terrain.activeTerrain == null`.**
Scene V03 punya `activeTerrain: {fileID: 0}`. Akibatnya:
- `RoadPath.SampleDeck` jatuh ke `FindFirstObjectByType<Terrain>()` — bisa
  ambil Terrain mana saja (termasuk Terrain di GameObject `BlitarTerrain`
  lama yang punya TerrainCollider terpisah, ref ke asset yang sama).
- `RoadTerrainFixer.FindTerrain()` punya fallback `GameObject.Find("BlitarTerrain")`.
- **Yang lebih bahaya:** EasyRoads3D & RA `GetTerrain` via raycast — jika ada
  terrain korup lain yang raycast-nya lebih dekat, RA akan mengira *itu*
  ground-nya.

**Mekanisme C — Tiga sistem jalan saling tak tahu.**
EasyRoads3D (punya `SetHeights` di DLL-nya, backup atas terrain utama ada di
`EasyRoads3Dv3\<GUID terrain>\`), Road Architect (full-map `SetHeights`),
dan carver custom (`RoadTerrainCarver`) — ketiga-tiganya menulis ke heightmap
yang sama tanpa koordinasi. Whichever jalan terakhir yang trigger write-nya,
menimpa hasil yang lain. Ini memperbesar peluang bug di salah satu paket
menyebarkan korup ke seluruh peta.

### 4.3 Writer-asli: EasyRoads3D v3 (terkonfirmasi kuat)

Bukti yang menghimpit ke satu tersangka:

1. **Backup EasyRoads bernama dengan GUID TerrainData yang korup.**
   `EasyRoads3Dv3\0912e4b5068272a49bd11b4ba82168e2\heightdata.backup`
   (8-byte header `1025 1025` + float32) — nama foldernya **persis GUID asset
   `BlitarRayaTerrain.asset`** yang direferensi scene V03. EasyRoads
   pasti mengoperasikan terrain ini.
2. **Backup itu SEHAT.** max = 0.6480, 94,3 % sel cocok dengan
   `(RAW/65535)×0.75`, nol sel > 1.0, puncak di cell (824,991) =
   posisi Kelud. Timestamp 19/11 22:32 — **sisi "sebelum korup"**.
   (Backup kedua, `f591dfa7…` = GUID `TerrainData_2ce7fe53…`, juga sehat
   tapi hanya max 0,13 — terrain partial/awalnya.)
3. **EasyRoads3D v3 menulis heightmap.** Sumbernya DLL
   (`Assets/EasyRoads3D/lib/EasyRoads3Dv3.dll` — tidak ada .cs), tapi string
   binary-nya memuat `SetHeights`, `GetHeights`, `doHeightmap`,
   `heightRatio`, `heightScale`, `heightmapFlag` — API write-heightmap ada
   di paket ini, dan log editor 28/11 menunjukkan `EasyRoads3Dv3Editor`
   aktif di editor.
4. **Semua writer C# lain sudah benar** (audit lengkap di §6) — dan
   `Terraforming.cs:229` (RA) sudah set `TTD.TerrainSize` sebelum job.
   File korup pertama muncul 17–18 Nov, bertepatan dengan masa EasyRoads
   dipasang & diaktifkan.

**Faktor korupsinya unik: `asset = (v/65535 × 0.75) × 32768`, R² = 0,997
di seluruh peta.** 32768 = 2¹⁵ = 65536/2 — pola kuantisasi "seolah range
heightmap 0..32768 (setengah uint16) alih-alih 0..1". Konsisten dengan bug
internal EasyRoads yang men-scale normalized height ke domain 15-bit
(sekitar `heightRatio`/`heightScale` internal mereka) lalu menulisnya balik
tanpa normalisasi. Karena DLL-nya tertutup, baris persisnya tidak bisa
ditunjuk — tapi jejak forensik (siapa yang punya backup terrain ini +
siapa yang punya `SetHeights` + semua kandidat lain bersih) sudah
cukup kuat.

> **Catatan:** tidak perlu membalik korup sel-sel per sel — sumber
> ground-truth ganda masih utuh (file `.raw` **dan** `heightdata.backup`
> EasyRoads), jadi perbaikan paling aman adalah **regenerate** (§5).

---

## 5. Perbaikan yang direkomendasikan (urutan)

### 5.1 Regenerate terrain dari RAW (sumber kebenaran, belum korup)

Dua sumber ground-truth sehat tersedia (cross-check satu sama lain):

| Sumber | Lokasi | Status |
|---|---|---|
| RAW asli | `Assets/Terrain/BlitarRaya/blitar_raya_heightmap.raw` | utuh (18/11 11:23) |
| Backup EasyRoads | `EasyRoads3Dv3\0912e4b5068272a49bd11b4ba82168e2\heightdata.backup` | sehat (max 0.648, 94% match RAW, 19/11 22:32) |

```
1. Simpan dulu: scene V03 (isi road RA/EasyRoads/Roads_V3) + seluruh
   folder EasyRoads3Dv3\ (backup sehat adalah satu-satunya salinannya).
2. Hapus TerrainData korup:
   - Assets\Terrain\BlitarRaya\BlitarRayaTerrain.asset  (referensi scene V03)
   - Assets\Terrain\BlitarTerrain.asset                  (terrain lama)
   - Assets\Terrain\TerrainData_*.asset  (2 file di luar BlitarRaya)
   - Assets\Terrain\BlitarRaya\TerrainData_*.asset  (5 file RA history)
   (RA "Storage" history di Library/UserSettings juga perlu dibersihkan
   bila ada, supaya RA tidak restore korup berikutnya.)
3. Jalankan ulang menu builder V03 → Generate.
   (Builder sudah `DeleteAsset` + `CreateAsset`, jadi aman re-run.)
4. Setelah terrain sehat: cek "Diagnose Terrain vs Roads" — expect all
   roadY ≈ terrainY (diff < 5 m).
```

**Jangan** gunakan menu "Restore Original Terrain" dari
`RoadTerrainDiagnostics` — backup `TerrainConformBackup.json` hanya menyimpan
sel yang di-conform (pita 12 m di sekitar road), bukan seluruh peta. Dengan
93,5 % sel korup, restore dari backup itu tidak akan menyembuhkan apa-apa.

### 5.2 Putus loop umpan-balik RA

Di `RoadArchitect/Scripts/Terrain/Terraforming.cs`, `ApplyHeights` menulis
seluruh peta. Ini by-design di paket RA (mereka menyalin TTD.heights utuh).
Solusi non-invasif: **setelah regenerate terrain, jangan edit road RA lagi
sampui EasyRoads3D `ERTerrain` dipastikan tidak aktif / tidak akan menulis
heightmap lagi.**

Alternatif: disable EasyRoads3D `ERTerrain` component di `BlitarTerrain`
jika EasyRoads bukan pipeline yang mau dipakai ke depan (pipeline V03 sudah
pakai custom RoadPath + RA untuk jaringan utama).

### 5.3 Set `Terrain.activeTerrain`

Di akhir `BlitarRayaV03Builder.Build()`, tambahkan:

```csharp
Terrain.activeTerrain = terrain;
```

Ini mengakhiri ambiguitas `FindFirstObjectByType<Terrain>()` dan membuat
`RoadPath.SampleDeck` & `RoadTerrainFixer` selalu memilih terrain yang benar.

### 5.4 (Opsional) Hapus salah satu dari dua `Terrain` reference

Scene V03 punya **dua** object dengan `m_TerrainData` ke GUID yang sama:
satu di `TerrainCollider` (`&474705278`) dan satu di `Terrain` (`&474705279`),
keduanya di GameObject `BlitarTerrain`. Ini normal untuk Terrain (Terrain
memang punya TerrainCollider terpisah), tapi pastikan tidak ada GameObject
lain (mis. sisa EasyRoads "Blitar Road Network") yang juga punya Terrain aktif
yang raycast-nya bisa lebih dekat dari terrain utama.

---

## 6. Tabel semua writer heightmap di proyek (audit lengkap)

| # | File | Baris | Apa yang ditulis | Normal? |
|---|---|---|---|---|
| 1 | `Assets/Editor/BlitarRayaV03Builder.cs` | 211 | `td.SetHeights(0,0,heights)` dari RAW | ✅ benar |
| 2 | `Assets/Script/RoadTerrainCarver.cs` | 43 | `td.SetHeights(0,0,h)` setelah stamp | ✅ benar |
| 3 | `Assets/Script/Editor/RoadTerrainDiagnostics.cs` | 186 | Restore dari backup | ✅ benar |
| 4 | `Assets/Script/Editor/RoadTerrainDiagnostics.cs` | 371 | Conform pass | ✅ benar ( Clamp01 baris 360) |
| 5 | `Assets/RoadArchitect/Scripts/Terrain/Terraforming.cs` | 541 | `ApplyHeights` — SELURUH peta | ⚠️ by-design, tapi menyebarkan korup |
| 6 | `Assets/RoadArchitect/Scripts/Terrain/Terraforming.cs` | 591 | Restore dari history | ⚠️ bisa restore korup |
| 7 | `Assets/EasyRoads3D/lib/EasyRoads3Dv3.dll` | (DLL, string `SetHeights`/`doHeightmap`) | write heightmap | ⚠️ **pelaku korup** (§4.3) |

Seluruh kode C# custom & RA yang ada di proyek sudah benar (semua pakai
`(y − terrainPos.y) / size.y` + `Clamp01`). Korup berasal dari write
EasyRoads3D (DLL) yang men-scale normalized height ke domain 15-bit
(×32768) lalu menulisnya balik.

---

## 7. Referensi cepat file

| Peran | Path |
|---|---|
| Sumber kebenaran heightmap | `Assets/Terrain/BlitarRaya/blitar_raya_heightmap.raw` |
| Script DEM | `MapData/prepare_blitar_dem.py` |
| Builder scene V03 | `Assets/Editor/BlitarRayaV03Builder.cs` |
| RA terrain write | `Assets/RoadArchitect/Scripts/Terrain/Terraforming.cs` |
| RA coordinate mapping | `Assets/RoadArchitect/Scripts/Terrain/TerrainModificationUtility.cs` |
| Road custom (deck) | `Assets/Script/RoadPath.cs` |
| Carver custom | `Assets/Script/RoadTerrainCarver.cs` |
| Fixer custom | `Assets/Editor/RoadTerrainFixer.cs` |
| Diagnostics + conform RA | `Assets/Script/Editor/RoadTerrainDiagnostics.cs` |
| Backup conform (TIDAK cukup untuk recovery) | `Assets/TerrainConformBackup.json` |
| Output diagnose (bukti korup) | `RoadDiagnostics.txt` |
| TerrainData korup (referensi scene V03) | `Assets/Terrain/BlitarRaya/BlitarRayaTerrain.asset` |
