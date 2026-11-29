# Fix Log: Chase Cameras (Jauh/Dekat) Appearing in Front of the Car

**Date:** 2026-11-22
**Scene:** `BilarRaya_V03` (BlitarRaya_V03)
**Car:** 2002 Acura RSX Type-S
**Affected script:** `Assets/Script/CameraSwitcher.cs`

## Symptom

The two chase camera presets — **Jauh** (far) and **Dekat** (near) — rendered from
**in front of the car** looking backward at it, instead of behind it like GT4/Forza-style
follow cameras. The rigid presets (Atas, Hood) also felt wrong.

## Root Cause

`CameraSwitcher` (on **Main Camera**) builds its chase position from the target's yaw:

```csharp
Quaternion yawRot = Quaternion.Euler(0f, smoothYaw, 0f);
Vector3 wanted = target.position + yawRot * p.offset;   // offset Z is negative => behind
```

The `target` field was assigned to **`Sketchfab_model`** — the imported visual child of
the RSX — which is rotated exactly **180° relative to the car root**:

| Node | Euler Y |
|---|---|
| `2002 Acura RSX Type-S` (root, has CarController + wheels) | 71.94° |
| `Sketchfab_model` (visual child, target at the time) | 251.94° |

Because the target's yaw is 180° off, `yawRot * offset` placed the camera on the
**opposite** side of the car — visually in front — and the camera looked back at the car.

## Fix

Reassigned `CameraSwitcher.target` on Main Camera from `Sketchfab_model` to the car
root **`2002 Acura RSX Type-S`** (done live in-editor via the unity-open-mcp bridge;
gate validation passed, no new errors). The scene must be **saved (Ctrl+S)** after this change.

## Verification

- Re-read `CameraSwitcher.target` after the edit → points at the root (Y = 71.94°).
- Play the scene: Jauh and Dekat should now sit behind the car and look forward along it.

## Follow-up (same day): Atas / Hood still broken

After retargeting, the **Atas** and **Hood** presets were still wrong — camera floated
high above the terrain with the car nowhere in view. Two more causes were found and fixed:

1. **Root scale bug in rigid mode.** The RSX root has `lossyScale = 47.75` (the Sketchfab
   model inside is scaled down to compensate). `target.TransformPoint(p.offset)` multiplies
   the offset by that scale, so the hood/atas cameras ended up ~47× higher/further than
   authored. Fixed in `CameraSwitcher.cs` rigid branch:
   ```csharp
   // before: desPos = target.TransformPoint(p.offset);
   desPos = target.position + target.rotation * p.offset;   // world meters, no scale
   ```
   (Chase mode was unaffected — it already used `position + yawRot * offset`.)

2. **Old `FollowCamera` script still enabled on Main Camera.** `CameraSwitcher` was added
   as a *replacement* for `FollowCamera` (its header comment even says to disable the old
   one), but `FollowCamera` was still active and both scripts fought over the camera every
   frame. Disabled `FollowCamera` on Main Camera and saved the scene.

### Verification (play mode, via MCP captures)

- **Atas** — hood/roof visible at bottom of frame, road ahead. ✔
- **Hood** — classic hood-mounted view of the road. ✔
- **Jauh** — camera behind the car looking at its rear. ✔

### Editor gotcha

Unity's toolbar was set to **Play Focused** — play mode only advances frames while the
Unity window has OS focus, so remote verification showed a frozen game (`Time.frameCount`
stuck at 1). Focusing the Unity window resumed the player loop. Also note: the MCP bridge
refuses scene mutations during play mode — stop play first, edit, then re-enter play.

## Lessons / Notes

- **Always bind follow-camera targets to the physics root** (the node carrying
  `CarController`), never to imported model children. Sketchfab/model-asset children
  often carry baked-in rotation offsets (this one is flipped 180°), which silently
  inverts any yaw-based math (chase cams, minimap rotation, audio panning, etc.).
- The RSX's `Sketchfab_model` child being 180°-flipped from its root is a known quirk
  of this car's setup (see also the RSX swap and collider fix logs).
- Diagnosed by querying live transforms through the unity-open-mcp bridge:
  car root vs. child rotations, then reflecting on `CameraSwitcher.target`.
