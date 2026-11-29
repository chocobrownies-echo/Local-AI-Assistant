# Prompt handoff — Perbaiki Terrain korup + konversi Blitar Road Network (EasyRoads3D → Road Architect)

> Paste seluruh teks di bawah ke sesi chat baru. Bagian A adalah WAJIB; bagian B adalah target tambahan ("kalau bisa").

---

## Konteks (baca dulu, jangan di-re-investigate dari nol)

- **Proyek:** `C:\Users\NITRO\EastJavaRacing` — Unity 6000.6.7f1, target Android.
- **Scene utama:** `Assets/Scenes/BlitarRaya_V03.unity` (scene `BlitarRaya_V03`).
- **Laporan forensik lengkap sudah ada — BACA dulu:** `Docs/terrain-road-architect-logika.md`.
  (Isi: logika pipeline terrain, fleksibilitas, interaksi Road Architect, root cause korup, tabel audit writer, timeline, referensi file.)
- Peta: Blitar Raya fiktif, 13×16 km. Heightmap 1025×1025, `size = (13000, 1800, 16000)`.
  Elevated legitimate max = **0.6875** normalized (puncak Kelud ≈ 0.648). **Selapapun > ~0.9 = korup.**
- Konvensi indeks heightmap Unity (semua kode sudah konsisten, **jangan "disederhanakan"**):
  `heights[i0,i1]` dengan `i0` dari world **Z**, `i1` dari world **X**; sel→world pakai pembagi `(res-1)`.

### Status terrain SAAT INI (korup)

- `Assets/Terrain/BlitarRaya/BlitarRayaTerrain.asset` (dipakai scene V03, GUID `0912e4b5…`)
  heightmap-nya menyimpan nilai ≈ `sehat × 32768` (max **21232** → tinggi dunia ~38 juta m).
  Ini = "dinding hitam raksasa" yang terlihat di scene.
- 7 dari 9 TerrainData asset di `Assets/Terrain*` ikut korup.
- **Dua sumber ground-truth SEHAT tersedia (saling cross-check):**
  1. `Assets/Terrain/BlitarRaya/blitar_raya_heightmap.raw` (uint16 LE, row 0 = selatan, utuh).
  2. `EasyRoads3Dv3/0912e4b5068272a49bd11b4ba82168e2/heightdata.backup`
     (8-byte header `1025 1025` + float32, sehat, max 0.648, 19/11 22:32).
- **JANGAN** pakai menu "Road Architect/Restore Original Terrain" untuk pulih full-map:
  `Assets/TerrainConformBackup.json` hanya menyimpan sel di pita jalan, bukan seluruh peta.
  **Pulih = regenerate dari RAW** (re-run builder).
- **JANGAN** percaya history RA di `Storage`/`Library` — sudah tercemar korup.

### Tiga sistem jalan yang HIRARKIS-nya berbeda (ini sumber gesekan)

| Sistem | Object di scene | Write heightmap? |
|---|---|---|
| **Road Architect (RA)** (paket) | `RoadArchitectSystem1`, `Road1..4`, `Inter1..4` | Ya — full-map `SetHeights` (`Terraforming.cs:209/541`) |
| **EasyRoads3D v3** (paket, DLL) | `Blitar Road Network` (+ `ERTerrain` di `BlitarTerrain`) | Ya — `SetHeights`/`doHeightmap` di `EasyRoads3Dv3.dll` |
| **RoadPath/RoadBuilder** (custom) | `Roads_V3` | Ya — `RoadTerrainCarver` (stamp lokal) |

Ketiganya menulis ke heightmap yang sama tanpa koordinasi → koresponsi antar write.

### Builder terrain (sumber kebenaran pembuatan)

`Assets/Editor/BlitarRayaV03Builder.cs` — menu generate scene V03:
- `td.size = (13000, 1800, 16000)`, `heights[y,x] = (v/65535) × 0.75`.
- Sudah `DeleteAsset` + `CreateAsset` → **aman di re-run**.
- **BUG masih ada:** builder TIDAK menyet `Terrain.activeTerrain` (scene sekarang
  `activeTerrain: {fileID: 0}`) → fallback `FindFirstObjectByType<Terrain>()` bisa
  salah pilih. Perbaiki di bagian A.

---

## TUJUAN A — Perbaiki Terrain korup (WAJIB)

Bekerja berurutan, verifikasi tiap fase, jangan lanjut sebelum fase sebelumnya bersih.

**Fase A0 — Backup (jangan dilewatkan):**
1. Salin scene `BlitarRaya_V03.unity` → `Backups/BlitarRaya_V03.before-fix.<tanggal>.unity`.
2. Salin seluruh folder `EasyRoads3Dv3/` (isi backup sehat di dalamnya) → `Backups/EasyRoads3Dv3.before-fix/`.
3. Salin `Assets/Terrain/BlitarRaya/blitar_raya_heightmap.raw` → `Backups/`.

**Fase A1 — Regenerate terrain dari RAW:**
1. Di Unity Editor, jalankan ulang menu builder V03 (generate) supaya
   `BlitarRayaTerrain.asset` dibuat ulang dari `blitar_raya_heightmap.raw`.
2. Verifikasi: high-map max kembali ≤ 0.6875 (sekitar 0.648), tidak ada sel > 0.9.
   (Bisa cek via skrip kecil `terrain.terrainData.GetHeights` → max, atau
   re-parse asset dengan UnityPy seperti di laporan forensik.)

**Fase A2 — Bersihkan artefak korup:**
1. Hapus TerrainData korup yang SISA (bukan yang baru dibuat builder):
   - `Assets/Terrain/BlitarTerrain.asset`
   - `Assets/Terrain/TerrainData_52682214-….asset`, `Assets/Terrain/TerrainData_ebe67bb1-….asset`
   - `Assets/Terrain/BlitarRaya/TerrainData_*.asset` (5 file RA history)
   - Bersihkan juga RA "Storage" history di `Library`/`UserSettings` bila ada,
     supaya RA tidak restore korup lagi.
2. Pastikan scene tidak lagi ref ke GUID TerrainData yang dihapus.

**Fase A3 — Putus loop umpan-balik & set activeTerrain:**
1. Di `BlitarRayaV03Builder.cs`, tambahkan di akhir `Build()`:
   ```csharp
   Terrain.activeTerrain = terrain;
   ```
2. **Disable write-terrain EasyRoads3D** supaya tidak ada lagi pihak ketiga
   yang menulis heightmap: nonaktifkan komponen `ERTerrain` di `BlitarTerrain`
   (atau set flag "do not modify terrain" bila EasyRoads punya opsi itu).
   EasyRoads tetap boleh dipakai untuk EXTRACTION layout (Fase B1), tapi tidak
   boleh menulis terrain setelah konversi.
3. (Opsional, direkomendasikan) Rapikan agar hanya SATU sistem jalan yang
   menulis terrain — setelah konversi selesai (Fase B), `Roads_V3` custom dan
   RA cukup satu yang jadi "penulis" terrain; lainnya read-only.

**Fase A4 — Verifikasi akhir A:**
1. Jalankan `Road Architect/Diagnose Terrain vs Roads` → expected
   `roadY ≈ terrainY` (diff < 5 m) untuk semua node.
2. Screenshot scene: tidak ada lagi dinding hitam; terrain = relief Blitar Raya
   normal (Blitar ~174 m, Kelud rim ~1285 m sesuai MEMORY).
3. `RoadDiagnostics.txt` di root proyek harus menunjukkan diff kecil.

> **STOP HINGGA SINI.** Setelah fase A4 hijau, laporkan hasil ke user sebelum lanjut ke Tujuan B.

---

## TUJUAN B — Konversi "Blitar Road Network" (EasyRoads3D) → Road Architect (target tambahan, "kalau bisa")

Tujuan: **layout jalan yang SAMA persis** (centerline, irisan, lebar, elevasi),
tapi dibangun ulang di atas **Road Architect**, bukan EasyRoads3D. Setelah
berhasil, EasyRoads tidak lagi jadi sumber jalan aktif.

Penting: EasyRoads3D v3 itu DLL tertutup (`Assets/EasyRoads3D/lib/EasyRoads3Dv3.dll`),
tidak ada .cs. Jadi cara yang andal = **ekstraksi runtime** lewat skrip Editor
yang membaca object di scene, BUKAN membaca kode EasyRoads.

**Fase B0 — Inspeksi API & inventaris (read-only dulu):**
1. Inspeksi public API EasyRoads3D v3 (via reflection / IntelliSense / decompiler
   ringan) untuk menemukan: class road, cara ambil control points / centerline,
   lebar (width/laneWidth), elevasi, dan flag irisan.
2. Inspeksi object `Blitar Road Network` di scene: list semua road + child-nya,
   komponen apa yang terpasang, berapa jumlah road, mana yang bersilangan.
3. Buatkan **rekap layout** (bisa JSON/txt): per road — id/nama, daftar titik
   centerline (world-space), width, elevation, dan daftar irisan (posisi world +
   road mana yang bertemu).
   Simpan rekap ke `Backups/blitar-road-network-layout.<tanggal>.json`.
   **Ini satu-satunya salinan layout** — jaga-jaga sebelum EasyRoads dihapus.

**Fase B1 — Ekstraksi centerline (skrip Editor):**
1. Buat skrip `Assets/Editor/EasyRoadsToRAConverter.cs`.
2. Untuk setiap road EasyRoads: sample centerline-nya ke N titik world-space
   (N cukup rapat, mis. tiap ~5–10 m, atau cukup di setiap control point bila
   spline-nya cukup untuk mereproduksi bentuk).
3. Output: `List<(Vector3[] centerline, float width, float? baseY, string id)>`
   + daftar irisan.
4. Verifikasi visual dulu: plot centerline yang terekstrak (Gizmos / line renderer
   sementara) dan bandingkan dengan road EasyRoads yang ada — harus numpang
   (overlap) pas. Kalau tidak overlap, perbaiki ekstraksi SEBELUM lanjut.

**Fase B2 — Bangun road Road Architect dari layout:**
1. Buat/gunakan `RoadSystem` RA. Saran: buat **RoadSystem baru** khusus jaringan
   ini (mis. `BlitarRoadNetwork_RA`) supaya tidak bercampur dengan `Road1..4`
   yang sudah ada; atau masukkan ke `RoadArchitectSystem1` — pilih yang rapi,
   dokumentasikan pilihannya.
2. Untuk setiap road terekstrak: buat `Road` + `RoadSpline`, set node-node spline
   ke titik centerline, set lebar sesuai `roadDefinition`/`laneWidth` EasyRoads
   asli, set `matchHeightsDistance` & `maxGrade` yang masuk akal.
3. Untuk setiap irisan: buat `RoadIntersection` RA di posisi yang sesuai
   (RA punya sistem irisan sendiri; pastikan height irisan = elevasi road di sana).
4. **Overlap check:** setelah dibuat, bandingkan mesh road RA vs road EasyRoads
   (sebelum EasyRoads dihapus). Harus numpang. Kalau ada yang bergeser, koreksi
   node/width.

**Fase B3 — Conform terrain ke road RA baru + verifikasi:**
1. Jalankan `Road Architect/Conform Terrain to Roads` (pass conform custom yang
   sudah benar di `RoadTerrainDiagnostics.cs:360`) supaya terrain mengikuti
   road RA — sama seperti yang dilakukan untuk `Road1..4`.
2. Jalankan `Road Architect/Diagnose Terrain vs Roads` → expected diff < 5 m di
   semua road baru.
3. Screenshot: jalan terlihat benar, tidak mengambang/tenggelam, irisan flush.

**Fase B4 — Cleanup (HANYA setelah B3 hijau):**
1. Hapus/nonaktifkan road EasyRoads `Blitar Road Network` + komponen `ERTerrain`
   (yang masih tersisa) supaya EasyRoads tidak lagi menulis terrain/jalan ganda.
   (Backup layout B0 + folder EasyRoads3Dv3 sudah disalin di A0, jadi aman.)
2. Pastikan hanya RA (dan/atau `Roads_V3` custom bila masih dipakai) yang jadi
   sumber jalan aktif + penulis terrain.
3. Simpan scene + asset.

**Fase B5 — Verifikasi akhir B:**
1. Diagnose lagi; screenshot membandingkan "sebelum (EasyRoads)" vs
   "sesudah (RA)" — layout harus identik.
2. Pastikan tidak ada lagi write heightmap dari EasyRoads (cek log/komponen).
3. Rapikan skrip konverter: beri header comment (sumber layout, cara re-run).

### Aturan main untuk Tujuan B
- **Layout tidak boleh berubah.** Kalau overlap check gagal, hentikan dan laporkan
  — jangan tebak-tebakan mengubah titik.
- **Backup layout (B0) adalah sumber kebenaran.** Semua keputusan konversi
  harus bisa ditelusuri ke file rekap itu.
- **Jangan sentuh `Road1..4` / `RoadArchitectSystem1` yang sudah sehat** kecuali
  memang perlu untuk irisan bersama.
- Jika API EasyRoads tidak bisa diekstrak dengan andal (mis. centerline tidak
  bisa dibaca), **laporkan temuan + batasan** ke user, jangan paksa konversi
  setengah jadi.

---

## Output yang diharapkan dari sesi ini
1. **Fase A selesai & terverifikasi** (terrain sehat, activeTerrain diset,
   EasyRoads tidak menulis terrain).
2. **Fase B selesai** (road RA replika layout EasyRoads, terrain conform,
   EasyRoads dibersihkan) — **atau** laporan jujur di fase B mana yang
   terhambat + alasannya + apa yang sudah terekstrak.
3. Perbarui `Docs/terrain-road-architect-logika.md` dengan bagian "RESOLVED"
   yang mencatat: apa yang diubah, tanggal, dan cara re-verify.
4. `RoadDiagnostics.txt` + screenshot sebelum/sesudah sebagai bukti.
