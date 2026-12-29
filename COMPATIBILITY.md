# JointRig 1.0.3 mesh compatibility guide

This guide covers plugins that modify skinned bodies or clothing in Koikatsu (KK) and Koikatsu Sunshine (KKS). It applies to gameplay, the character editor and Studio. The BepInEx plugin ID is `kk.kneerig`.

> **Track the outfit, the renderer binding, and your deformation separately.** A mesh swap can leave the outfit unchanged. A stable mesh reference can hide a new bone or BlendShape layout. A new copy can already contain your previous edit.

## 1. Handle binding changes

Keep one record per character and `SkinnedMeshRenderer` (SMR). Track the outfit slot and variant, the current `sharedMesh` reference, the data your plugin depends on, and your last contribution. Use instance IDs for diagnostics only.

| Observation | Possible cause | Action |
| --- | --- | --- |
| Same SMR, mesh `A → B` | Private clothing copy, preview, reload, or outfit change | Stop writing to A. Validate B before using cached data. Check outfit events and slot state separately. |
| Same SMR, `A → null → A` | JointRig refreshed the renderer's BlendShape slots | Skip the unbound interval. Resolve the named channels again. Let the owner finish the rebind. |
| Same mesh and counts | A bone slot was reused or channels were reordered | Verify the target bone references and channel names. Equal vertex counts alone cannot establish vertex correspondence. |
| Correction disabled, clone or channel still present | JointRig released a region but kept reusable data | Check the relevant weights and visible effect. Leave the copy and channels intact. |

When a binding changes, invalidate cached indices and pending writes for the old binding. Retain enough history to detect a copy of your last output. Recheck the binding immediately before committing deferred work.

## 2. What JointRig changes

**Mesh ownership.** JointRig can edit an eligible, readable, exclusively held mesh in place. If two characters share a garment mesh, JointRig may give one renderer a private copy to isolate changes. The garment cloning path excludes `o_body_a`. The `_KKClone` suffix is a diagnostic hint. Use the actual binding to determine ownership.

**Skinning.** JointRig controls selected joints per character and side. Some regions append helper bones or reuse unused slots. Expect changes to `smr.bones`, `mesh.bindposes`, and `mesh.boneWeights`. The same bone index can acquire a different meaning.

**Surface correction.** At binding time, JointRig builds or reuses BlendShapes with position deltas and, where applicable, normal deltas. During motion it sets absolute channel weights and updates skinning weights as needed. Normal pose updates leave the base vertex array and triangle topology intact.

**Rebinding.** To refresh Unity 5.6 renderer slots after a BlendShape rebuild, JointRig temporarily clears `sharedMesh`, assigns the mesh again, restores `bones`, `rootBone`, and `localBounds`, then restores retained weights by name. A setter hook can observe the intermediate state.

**Release.** Turning off a joint releases that region while other regions can remain active. Generated channels can remain at zero weight. During plugin teardown, JointRig attempts to restore an original mesh if it still exists and the renderer still uses the corresponding private copy.

## 3. Prevent cumulative deformation

Set an absolute target from input that excludes your own previous contribution. A garment compressed by 3 mm should still be compressed by 3 mm after copying, rebinding, or evaluating the same pose twice.

| Data source | What it contains | Integration rule |
| --- | --- | --- |
| `mesh.vertices` | Mesh-local base geometry, including direct vertex edits already written to this mesh | Check whether a copy inherited your edits. Bone motion and active BlendShape weights alone do not rewrite this array. |
| `smr.BakeMesh(scratch)` | A snapshot of the posed surface at the time of sampling | Sample into a private mesh after the pose you need. Account for your own active effect, coordinate space, and scale. Keep the snapshot out of the bind geometry. |

For direct vertex edits, retain the verified input and your last output per binding. On replacement, choose one of these paths.

- **Clean input verified.** Compute your displacement once from that input.
- **Previous output inherited.** Keep the existing result if the target is unchanged. For a changed target, recompute from the verified input after checking vertex correspondence.
- **Unknown origin or overlapping edits.** Skip the affected write until you can reconstruct a reliable input. Blind subtraction can damage another plugin's edit.

JointRig caches base vertices on some paths. An in-place geometry edit with the same mesh and vertex count may leave those samples stale. For persistent reshaping, finish before binding or supply a complete replacement binding when geometry changes. Avoid swapping meshes every frame.

### Clothing that follows a body edit

JointRig transfers selected corrections from nearby body triangles to fitted garments, such as deep hip flexion at a stocking cuff. It also applies independent clothing clearance. These paths do not propagate arbitrary third-party corrections.

For a compression plugin, map garment points to the body in a common coordinate space. Interpolate **your own body displacement** at each mapped point and apply it once to the garment input. Preserve fabric clearance. Copying final body positions can collapse that gap.

## 4. Write and release only what you own

### BlendShape channels

Use unique names. JointRig 1.0.3 uses names beginning with `KK_KneeRig_PSD_`, `KK_HipJCM_`, and `KK_AntiClip_`. Treat these as implementation details. If rebuilding a channel list, preserve other channels' names, frames, frame weights, position, normal and tangent deltas, and per-renderer weights including zeros.

This C# example assumes that your plugin created `MyPlugin_Fit` with a full weight of 100 and that the validated source mesh is also the displayed mesh.

```csharp
static bool TrySetFit(SkinnedMeshRenderer smr, Mesh expected, float amount01)
{
    if (smr == null || expected == null || smr.sharedMesh != expected)
        return false;

    int index = expected.GetBlendShapeIndex("MyPlugin_Fit");
    if (index < 0) return false;

    smr.SetBlendShapeWeight(index, 100f * Mathf.Clamp01(amount01));
    return true;
}
```

If the function returns `false`, skip the write and recheck the binding and channel. Never reuse a stale index.

### Skin weights and preview meshes

JointRig checks for external weight edits before uploading or restoring its working array. It can adopt a vertex's edited weight row if the row remains valid after temporary helpers are removed. Edits that depend on temporary slots may be overwritten.

- Merge changes into the current weights. Restoring a stale full array can overwrite unrelated edits. Resolve bones against the current skeleton and keep temporary `KB_*` helpers out of saved assets.
- Track the source and display meshes separately in preview tools. Restore the source only if the renderer still points to your preview and the source binding remains valid. Destroy only unused objects you created.

### Replacing a mesh after subdivision (MeshHandoffV1)

For an active body or knee-bound stocking, use `KK_KneeRig.MeshHandoffV1` on the Unity main thread. Discover the type on the loaded `kk.kneerig` assembly if the dependency is optional. This API is available in 1.0.3.

1. Save the current renderer and source mesh. Make a private direct copy with unchanged skin rows, vertex order and bindposes. Preserve the BlendShapes your editor needs. Immediately call `TryCleanCopy(source, copy)`. A successful call removes JointRig skin edits from the detached copy only. It does not change the visible mesh, triangles or BlendShapes. If the call returns false, do not subdivide inherited helper weights. Use a known clean source or defer the edit.
2. Subdivide the clean copy. Preserve the stock bone order and bindposes. Derive the new rows from the clean input. Recheck your own outfit identity, edit revision and source geometry after any asynchronous work. Discard stale jobs.
3. Immediately before assigning the result call `BeginSwap(renderer, source, next)`. A null return means JointRig cannot verify the current handoff. Otherwise assign the mesh synchronously, then invoke the returned delegate once after success, on the same frame. A cancelled job can discard the delegate. It holds no lock and performs no pre-commit writes. If you revert a partial assignment, restore your own renderer state before returning.
4. The completion checks the actual destination and binding again, retires the source record and invalidates the ownership cache. Normal pose processing rebuilds the new mesh. Keep the source alive until completion. Never invoke internal build methods from a hook.

When JointRig has not yet touched a clean mesh, normal editing before the first bind is sufficient. A failed handoff alone does not prove a mesh is clean. Shared meshes, previews and unrecognized targets are intentionally excluded. The optional Studio adapter watches `MeshData.Clone` and `MeshHandle.Swap` only on the allowlisted FleshSqueeze builds in `src/Adapters/FleshSqueezeAdapter.cs`. Do not run a second adapter for those methods. A hook observes operations and cannot cancel an external editor's own writes.

### JointRigInterop v1

Check for `KK_KneeRig.JointRigInterop` on the loaded JointRig assembly. This type is available in 1.0.3. Use the Unity main thread for every call, subscription and unsubscription. Optional integrations can check for the type and the `ApiVersion` constant before enabling the bridge.

**Read the baseline.** Call `JointRigInterop.TryGetStockSkinSnapshot(smr, sourceMesh, out snapshot)` with the exact current source mesh. The call can fail during setup, loss of ownership, replacement or retirement. Skip that pass on failure. A display proxy may differ from the source. Cache only for the same renderer, mesh and binding generation.

- `StockSkinSnapshot` is immutable. `VertexCount`, `BindCount`, `SlotCount`, `Weight(v)`, `Bindpose(i)` and `CopyWeightsTo(buffer)` expose value data. Reuse your buffer. The first read copies stock rows and poses. Subsequent reads reuse that snapshot until a layout change, accepted external row edit or release.
- `Affected(v)` is a conservative region mask, including zero-strength rows. `Reserved(i)` marks leased or reserved indices including aliases and inactive slots. Neither reports the exact delta this frame. Read actual live weights if that distinction matters. Preserve your own stock transforms for recycled slots.
- For a high-resolution surface fitted to a lower-resolution reference, measure the reference error against the **stock** deformation, then map the correction through the **live** linear skinning transform with your usual singularity guards. Comparing a live helper-displaced surface directly against a stock target can undo the intended correction. This calculation belongs to the fitting plugin.

**Observe changes.** Subscribe once to `JointRigInterop.Changed` and unsubscribe on teardown. It receives a `SkinChange` with `Renderer`, `Mesh`, `Changes` and `ExternalRevision`. Flags are merged per renderer/mesh pair until JointRig's next Update. Events describe invalidations, not a command stream or a same-frame synchronization barrier. Recheck current bindings, including Unity-null objects, before reading or writing. Changes queued during notification wait for another dispatch. A throwing handler is removed and logged.

| SkinChanges flag | Consumer action |
| --- | --- |
| Layout | Discard indices, poses and stock snapshots. |
| Weights / Uploaded | A submission pass ran. Uploaded means at least one native weight upload occurred. |
| ExternalWeights | Refresh stock data even when Uploaded is absent. ExternalRevision is local to a record, and can reset on rebind. A revision of -1 means unavailable. |
| Shapes | Refresh BlendShape names and indices after JointRig rebuilds the renderer. |
| Dropped / ReturnPending | Stop using the old record. A shared mesh can remain in use after retirement. |
| BonesRestored | Re-read the live bone table. |

**Return a borrowed mesh.** Use `BeginBorrowedMeshReturn` for a tracked loan. The returned callback is bound to that exact transition. Never combine two adapters or invoke both return protocols for a single swap.

```csharp
var finish = JointRigInterop.BeginBorrowedMeshReturn(smr, loan, original);
if (finish == null) return;  // Retry later or retain the loan.
smr.sharedMesh = original;
if (smr.sharedMesh == original) finish();
```

Complete synchronously in the same frame on success only. Discard the callback on cancellation. A failed recheck leaves the foreign data untouched. Re-read bones and the active mesh before further edits. Keep the target readable, with the original bindposes and stock-compatible weights. Release all secondary references, including inactive renderers, once finished. The short return watch expires after 30 frames. The existing MeshHandoffV1 copy protocol remains available.

**Private baking renderers.** A disabled renderer on a GameObject with all HideAndDontSave flags is excluded from binding candidates and signatures when its mesh is absent or also has all those flags. It still participates in ownership and bone lifetime checks. Avoid sharing an actively edited source with a baking renderer.

**Other arm solvers.** Automatic clavicle correction can write shoulder and arm transforms late in a frame. If an external solver owns the same arm trajectory, disable automatic clavicle correction for that side and test the remaining joint corrections separately.



## 5. Verify coexistence

JointRig normally processes joints around `ExpressionBone.LateUpdate`. The main game has fallback paths. Studio Timeline can reapply corrections after a seek or stop. The Changed event reports deferred invalidations. It does not signal that a frame has finished rendering. Make repeated evaluations safe even within one frame.

Use A for JointRig and B for your plugin. Compare the following cases against each plugin running alone.

| Test | Pass condition |
| --- | --- |
| Freeze the pose. Cycle A only, both, B only, both off. Repeat in reverse order. | Each switch state reproduces the same displacement. With both off, the surface returns to the game baseline. |
| Put the same garment on two characters. Edit one. | The other character's shape and weights stay unchanged. |
| Change outfit state, reload, open and close a preview. | Writes follow the current binding. No stale mesh is forced back onto the renderer. |
| Reorder channels without changing their count. | Weights follow channel names, including channels previously at zero. |
| Play, pause, seek, and return to the original pose. | With identical settled inputs, the surface returns to the same shape. |

For hip issues, vary one control at a time. Set **Hip contour** to zero to disable just the hip surface correction. Hip bone and skinning corrections can remain active. Separately disable **Reduce clothing clipping**, then test with the affected hip disabled. Restore the starting settings between checks.

Log both plugin versions, frame, character, outfit slot, SMR ID, old and new mesh IDs, relevant channel names and weights, and the reason a baseline was retained or rebuilt. Use **Export dump** to capture a reproduction. Review character names, plugin lists, and mesh data before sharing.

During a panel recording, search for `MESH_WRITE` to find observed direct assignments to `SkinnedMeshRenderer.sharedMesh`. The assembly and method identify the immediate writer. A write alone does not establish the cause of a problem. Reflection, native calls and edits to the contents of an existing mesh can go unrecorded.

## 6. Source map

Search these symbols in `JointRig_1.0.3_source.zip` from the [1.0.3 release](https://github.com/EeEeX4/KK_JointRig/releases/tag/v1.0.3). These are internal implementation references. Integration does not require calling them.

| Concern | Source file | Search symbols |
| --- | --- | --- |
| Clone and restore | `src/Skin/HcSkinStore.cs` | `EnsureExclusiveGarmentMesh`, `ClearSharedCache` |
| Bone slots and weights | `src/Skin/HcSkinStore.cs` | `CommitRegion`, `ReleaseMeshRegion`, `ComposeVertexCore` |
| External edits | `src/Skin/HcSkinWeightExchange.cs` | `MergeExternalRows`, `TryAdoptExternalRow` |
| Base geometry | `src/Skin/MeshSource.cs` | `GetOrigVertices` |
| Channel rebuild | `src/Surface/RigBlendShapes.cs` | `Capture`, `Rebind`, `Restore` |
| Channel writes | `src/Math/PoseWeights.cs` | `Visible`, `Write` |
| Hip and garment transfer | `src/Surface/HipJcmPsd.cs` | `TryBakeRenderer`, `TransferSurface`, `BindTrim` |
| Garment clearance | `src/Skin/GarmentAntiClip.cs` | `TryBakeCrotch`, `ApplyWeightsOnly` |
| Joint release | `src/Runtime/Lifetime.cs` | `ReleaseRegions` |
| Update hooks | `src/Host/Plugin.cs` | `PatchLateUpdate`, `PatchChaControlLateUpdateForce` |
| Pose evaluation | `src/Runtime/FramePipeline.cs` | `Commit`, `ReapplyAfterTimeline` |
| Stocking mesh replacement | `src/Skin/HcSkinStore.cs` | `HasHosieryLease`, `RestoreSkinCopy` |
| Diagnostic tracking | `src/Diagnostics/MeshWriterTrace.cs` | `AttachMeshWriters`, `DetachMeshWriters` |
| Mesh handoff | `src/Skin/MeshHandoff.cs` | MeshHandoffV1, TryCleanCopy, BeginSwap |
| Snapshots and notifications | `src/Skin/JointRigInterop.cs` | JointRigInterop, TryGetStockSkinSnapshot, Changed |
