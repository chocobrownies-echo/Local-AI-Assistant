# Prompt: Regenerasi Terrain Blitar Raya V03 (recovery dari korup)

> Salin blok di bawah ke sesi agent baru (ZCode/Claude di proyek ini). Sudah
> self-contained — tidak butuh konteks sesi sebelumnya. Detail forensik:
> `Docs/terrain-road-architect-logika.md`.

```
Kamu bekerja di proyek Unity C:\Users\NITRO\EastJavaRacing
(Unity 6000.6.7f1, Windows, CMD — tidak ada grep, pakai findstr /
PowerShell). Tugas bahasa: jawaban dalam Bahasa Indonesia.

## TUGAS
Terrain di scene BlitarRaya_V03 KORUP: heightmap menyimpan nilai sekitar
(healthy × 32768), max ~21232, padahal harusnya 0..1 (maks legal 0.6875).
Terrain top ≈ 38 juta meter = dinding hitam raksasa. Regenerasi terrain
dari sumber sehat + putuskan mekanisme penyebar korup + selamatkan semua
k kerjaan jalan yang ada di V03.

## FAKTA YANG SUDAH DIVERIFIKASI (jangan diulang, bisa dipakai langsung)
- Scene tujuan: Assets\Scenes\BlitarRaya_V03.unity — Terrain-nya merujuk
  GUID 0912e4b5068272a49bd11b4ba82168e2
  = Assets\Terrain\BlitarRaya\BlitarRayaTerrain.asset (KORUP).
- SCENE SUMBER builder: Assets\Editor\BlitarRaya_V02.unity.
  V02 TIDAK berisi Road Architect, tidak EasyRoads, tidak Roads_V3 —
  hanya terrain + hal-hal V02. Builder MENYALIN V02 -> V03 lalu
  HAPUS V03 lama dan bangun ulang.
- SUMBER KESEHATAN terrain (ground truth):
  * Assets\Terrain\BlitarRaya\blitar_raya_heightmap.raw (uint16 LE,
    1025×1025, row 0 = selatan). MASIH UTUH — JANGAN DISENTUH.
  * EasyRoads3Dv3\0912e4b5068272a49bd11b4ba82168e2\heightdata.backup
    (float32 1025×1025, sehat, max 0.648, 19/11 22:32) — cadangan.
- TerrainData asset KORUP (9 file, akan dihapus, termasuk .meta-nya):
  * Assets\Terrain\BlitarRaya\BlitarRayaTerrain.asset
  * Assets\Terrain\BlitarTerrain.asset
  * Assets\Terrain\TerrainData_52682214-2d68-489c-8c77-678c098e4b8f.asset
  * Assets\Terrain\TerrainData_ebe67bb1-3624-4c74-acc4-4752808fbdea.asset
  * Assets\Terrain\BlitarRaya\TerrainData_0b637e1b-e328-4daa-95e9-57b073d055c1.asset
  * Assets\Terrain\BlitarRaya\TerrainData_2ce7fe53-b554-489c-ac89-8cad1c9138d5.asset
  * Assets\Terrain\BlitarRaya\TerrainData_7b8caef3-7dc3-44e8-8f42-4b95b7e82ecd.asset
  * Assets\Terrain\BlitarRaya\TerrainData_c5a72cf8-9eee-45b7-a78e-a25458dbb609.asset
  * Assets\Terrain\BlitarRaya\TerrainData_e0c86474-5630-4692-ba2c-55be2c31ffc9.asset
- Builder: Assets\Editor\BlitarRayaV03Builder.cs
  * Menu: "EastJavaRacing/Build Blitar Raya V03 (DEM)"  (fungsi BuildMenu).
  * Alur: simpan scene terbuka -> buka V02 -> hapus V03 -> salin V02 jadi
    V03 -> hapus GameObject lama (kill list) -> BuildTerrain() dari RAW
    -> Roads_V3 -> rivers -> places -> ocean -> car & camera.
  * Pembaca RAW sudah benar: heights[y,x] = (v/65535) × 0.75;
    td.size = (13000, 1800, 16000); resolusi 1025; terrain di (0,0,0).
  * BUG: builder tidak pernah set Terrain.activeTerrain
    (scene sekarang activeTerrain: {fileID: 0}).
- Road Architect (paket) MELESTARIKAN korup: Terraforming.cs:209
  menyalin GetHeights SELURUH peta, :541 SetHeights(0,0,TTD.heights)
  tiap road diedit; history-nya disimpan di-disk ("Storage"). Selama
  terrain sehat perilaku ini aman.
- Assets\TerrainConformBackup.json HANYA memuat sel di pita jalan →
  JANGAN PERNAH pakai "Road Architect/Restore Original Terrain"
  untuk recovery full-map.

## PERINGATAN BESAR — JANGAN LUPA
Menu builder = REBUILD V03 dari V02. Akibatnya semua object yang HANYA ada
di V03 saat ini akan HILANG: jaringan Road Architect (RoadArchitectSystem1,
Road1..4, Inter1..4), jaringan EasyRoads3D ("Blitar Road Network"), dan
semua edit manual di V03 (camera, spawn, dll).
➜ Oleh karena itu LANGKAH 1 (backup prefab) dan LANGKAH 7 (pindah ulang
  prefab) WAJIB, bukan opsional.

## PROSEDUR (ikut urut; laporkan hasil tiap langkah; hentikan & laporkan
## jika hasil berbeda dari yang diharapkan — jangan lanjut menebak)

LANGKAH 1 — Backup ASEM (sebelum menyentuh apa pun)
- Backup ke Backups\terrain-corrupt-<yyyy-MM-dd>\ :
  a. Assets\Scenes\BlitarRaya_V03.unity  (versi korup terakhir, referensi)
  b. ke-9 TerrainData .asset + .meta di daftar di atas
  c. Assets\TerrainConformBackup.json
  d. Seluruh folder EasyRoads3Dv3\ dari root proyek (isi backup terrain sehat!)
  e. Assets\Editor\BlitarRaya_V02.unity
- Buat folder PrefabRestore\ di root proyek (di luar Assets, agar tidak
  ikut import).

LANGKAH 2 — Ekspor prefab jaringan jalan dari V03 (SEBELUM rebuild)
- Buka scene V03 di editor (bisa mode korup — tidak masalah, yang kita
  ambil object-nya, bukan visualnya).
- Ekspor ke PrefabRestore\ :
  a. GameObject "RoadArchitectSystem1" (penuh, subtree Road1..4 +
     Inter1..4) → PrefabRestore\RoadArchitectSystem1.prefab
  b. GameObject jaringan EasyRoads3D "Blitar Road Network" →
     PrefabRestore\EasyRoadsNetwork.prefab
  (Pakai PrefabUtility.SaveAsPrefabAsset, atau menu drag-to-Prefabs di
   Project window ke folder baru Assets\PrefabRestore\ sementara — jika
   harus di dalam Assets untuk drag, buat Assets\PrefabRestore\, ekspor,
   lalu pindahkan ke root PrefabRestore\ dan hapus folder di Assets.)
- JANGAN ekspor Road terrain asset apa pun selain yang di LANGKAH 1.

LANGKAH 3 — Hapus TerrainData korup
- Hapus 9 .asset + .meta dari daftar (AssetDatabase.DeleteAsset via
  editor atau delete file, lalu AssetDatabase.Refresh()).
- Cari lokasi RA "Storage" history: dir /s /b C:\Users\NITRO\EastJavaRacing
  | findstr /i storage — bila ada file history terrain (bukan di Assets),
  pindahkan ke folder backup (jangan delete permanen).
- JANGAN hapus: blitar_raya_heightmap.raw, folder EasyRoads3Dv3\,
  TerrainConformBackup.json.

LANGKAH 4 — Perbaiki builder (satu baris)
- Assets\Editor\BlitarRayaV03Builder.cs: di akhir BuildTerrain() (sebelum
  return terrain) tambahkan:
      Terrain.activeTerrain = terrain;
- Verifikasi tidak ada error compile.

LANGKAH 5 — Jalankan builder
- Dari editor: menu "EastJavaRacing/Build Blitar Raya V03 (DEM)".
- Tunggu selesai (DEM 1025² + roads + meshes). Ia otomatis hapus V03 lama
  & rebuild dari V02.

LANGKAH 6 — Verifikasi terrain (WAJIB lulus sebelum lanjut)
- Max heightmap asset baru ≤ 0.70 (puncak Kelud ≈ 0.648). Cek via script
  kecil: Terrain.activeTerrain.terrainData.GetHeights, ambil max.
- Scene: tidak ada dinding hitam; kubah Kelud terlihat di utara.
- "Road Architect/Diagnose Terrain vs Roads" (jika jaringan RA sudah ada
  di scene — baru ada setelah LANGKAH 7): expect diff(road-terr) < ~10 m,
  bukan ratusan ribu meter.
- Simpan scene + AssetDatabase.SaveAssets().

LANGKAH 7 — Pindahkan ulang jaringan jalan
- Instantiate PrefabRestore\RoadArchitectSystem1.prefab ke scene V03.
- Setelah instantiate: jalankan update/rebuild RA per road (sesuaikan
  dengan API RA yang ada — biasanya tombol "Update Road" per Road, atau
  menu Road Architect yang tersedia), lalu "Road Architect/Conform
  Terrain to Roads" (file ini sudah benar, :360).
- Instantiate PrefabRestore\EasyRoadsNetwork.prefab hanya jika user mau
  menyimpan jaringan EasyRoads. JIKA DIINSTANSIASI: nonaktifkan dulu
  komponen ERTerrain / flag write-terrain-nya (doHeightmap) — itu
  tersangka korup — sebelum jaringan itu boleh jalan di editor lagi.
- Jalankan "EastJavaRacing/Reseat Roads on Terrain" untuk Roads_V3.
- Simpan scene + assets.

LANGKAH 8 — Cegah kekambuhan
- Konfirmasi Terrain.activeTerrain terisi (bukan {fileID: 0}).
- Laporkan: (a) TerrainData korup yang dihapus, (b) file Storage RA yang
  dibersihkan, (c) status ERTerrain (dimatikan / dibuang),
  (d) hasil Diagnose akhir (avg diff road-terrain).

## ATURAN KESELAMATAN
- Setiap file yang dihapus/dipindah: sebutkan path-nya di laporan.
- blitar_raya_heightmap.raw, MapData\prepare_blitar_dem.py, dan
  Assets\RoadArchitect\ (paket): HANYA BACA — jangan modifikasi.
- Ini bukan repo git — jangan commit; seluruh proteksi = folder Backup
  di LANGKAH 1.
- Jika langkah verification GAGAL: berhenti, laporkan output persisnya,
  dan tanyakan — jangan coba recovery buta.
```

## Catatan untukmu (bukan bagian prompt)

1. **Keputusan sebanding denganmu sebelum eksekusi:** maukah jaringan
   EasyRoads3D dipertahankan? Kalau tidak, lewati bagian EasyRoads di
   LANGKAH 2/7 (lebih ringan). Road Architect hampir pasti dipertahankan
   (itu jaringan utama RA di scene).
2. Jika ternyata object RA/EasyRoads di V03 sudah di-prefab di Assets
   (cek dulu: `findstr /s /n "RoadArchitectSystem1" Assets\**\*.prefab`
   atau cari di Hierarchy lalu lihat ikon), LANGKAH 2 cukup "catat
   path prefab-nya", tidak perlu ekspor ulang.
3. Backup EasyRoads `heightdata.backup` di root `EasyRoads3Dv3\` adalah
   **satu-satunya salinan sehat kedua** selain RAW — wajib ikut di
   LANGKAH 1d.
