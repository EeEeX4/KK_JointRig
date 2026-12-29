# JointRig 1.0.4 mesh compatibility guide

This guide covers plugins that modify skinned bodies or clothing in Koikatsu (KK) and Koikatsu Sunshine (KKS). It applies to gameplay, the character editor and Studio. The BepInEx plugin ID is `kk.kneerig`.

> **Track the outfit, the renderer binding, and your deformation separately.** A mesh swap can leave the outfit unchanged. A stable mesh reference can hide a new bone or BlendShape layout. A new copy can already contain your previous edit.

## Quick start for developers and AI agents

[Integration coverage](#integration-coverage) · [Mesh handoff](#replacing-a-mesh-after-subdivision-meshhandoffv1) · [Snapshots and events](#jointriginterop-v1) · [C# examples](#c-integration-examples) · [Hip controls](#isolate-a-hip-or-thigh-issue) · [Troubleshooting](#triage-a-failed-integration)

Identify the game, loaded DLL, BepInEx ID and version first. KK uses `KK_JointRig.dll`. KKS uses `KKS_JointRig.dll`. Both expose types under `KK_KneeRig`. Check the loaded assembly for each API you use. A filename or an old configuration entry cannot establish support.

| What your plugin does | First action | When to stop or defer |
| --- | --- | --- |
| Adjusts its own BlendShape | Resolve the channel by name on the current display mesh. Set an absolute weight. | Missing channel or changed binding. Reacquire before writing. |
| Fits clothing or a high-resolution mesh | Read a stock snapshot from the source. Keep the posed surface separate. | Unknown baseline, changed vertex correspondence or unavailable snapshot. Defer the edit. |
| Subdivides a bound body or stocking | Clean a detached direct copy **before** changing topology. Start a swap only at commit time. | Cleaning fails, the source changes or the completion callback is null. Leave the live binding alone. |
| Returns a borrowed mesh | Use `BeginBorrowedMeshReturn` for that transition. | Ownership or target validation fails. Keep both meshes alive and retry only after revalidation. |
| Already has a swap adapter | Check the integration table below and the running Harmony owners. | The transition already has a handler. Do not install another. |

Run every JointRig API call, event subscription and completion callback on Unity's main thread. For background jobs, copy value data first. On return, recheck the character, outfit, renderer, source mesh and edit revision. A mesh can change in place. An event may arrive after the decision to write.

### Integration coverage

These results describe specific test paths during 1.0.3 development. They do not guarantee compatibility with every build, outfit or combination.

| Integration | Evidence | Guidance |
| --- | --- | --- |
| StudioFleshFit 1.8.2 | KK only. The actual DLL ran 12 cases with synthetic skinned meshes in headless Studio. KKS was not tested. | Keep source and display meshes separate. Test both orders of fitting and binding. Bend, straighten, then restore. Verify the binding after the first bend. |
| FleshSqueeze preview.27 | KK and KKS have a built-in Studio adapter for the two builds below. Tests used a stand-in for clone and swap. No full live animation test with the actual plugin. | Check the module version ID and startup log. The adapter observes `MeshData.Clone` and `MeshHandle.Swap`. It cannot veto the editor's own write. |
| Clothing BlendShape | Real KK 1.0.0 and KKS 1.0.1 components on synthetic renderers in headless Studio. Authored and correction channels were checked separately. | Preserve other plugins' channels and restore by name after rebuilding. Test zero weights too. |
| XUnity AutoTranslator | KK 5.6.2 and KKS 5.2.0. Checked all four panel languages in Studio and translation of a separate control. | JointRig pauses translation only while drawing its own panel and respects an existing pause. Leave global translation settings alone. |

**FleshSqueeze build check.** Compare `assembly.ManifestModule.ModuleVersionId` with the value for the loaded BepInEx ID. A matching version string alone is insufficient.

| Game | BepInEx ID | Module version ID | Legacy Harmony owner |
| --- | --- | --- | --- |
| KK | `fleshsqueeze.kk` | `eacfb3ed-ef84-4f7b-8dd9-79d9c3a6c2b2` | `kk.kneerig.fusion.rebind` |
| KKS | `fleshsqueeze.kks` | `0e89abef-dcf9-49bf-9134-3375a23d2133` | `kks.kneerig.fusion.rebind` |

Look for `FleshSqueeze mesh handoff enabled` in the BepInEx log. An unknown build is skipped. A legacy owner or `kk.kneerig` on either hook also prevents duplicate installation. An allowlisted build still needs compatible method signatures and a valid binding for each operation.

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

**Mesh ownership.** JointRig can edit an eligible, readable, exclusively held mesh in place. It may clone shared garments. From 1.0.4, JointRig can also give a character a private copy of a cached body, silhouette or shadow mesh before binding, even if only one character is visible. Body copies retain the source name. Reacquire the renderer and compare mesh references after scene loads and binding changes. The garment suffix `_KKClone` is only a diagnostic hint.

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

Use unique names. JointRig 1.0.4 uses names beginning with `KK_KneeRig_PSD_`, `KK_HipJCM_`, and `KK_AntiClip_`. Treat these as implementation details. If rebuilding a channel list, preserve other channels' names, frames, frame weights, position, normal and tangent deltas, and per-renderer weights including zeros.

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

For an active body or knee-bound stocking, use `KK_KneeRig.MeshHandoffV1` on the Unity main thread. Discover the type on the loaded `kk.kneerig` assembly if the dependency is optional. This API is available since 1.0.3.

1. Save the current renderer and source mesh. Make a private direct copy with unchanged skin rows, vertex order and bindposes. Preserve the BlendShapes your editor needs. Immediately call `TryCleanCopy(source, copy)`. A successful call removes JointRig skin edits from the detached copy only. It does not change the visible mesh, triangles or BlendShapes. If the call returns false, do not subdivide inherited helper weights. Use a known clean source or defer the edit.
2. Subdivide the clean copy. Preserve the stock bone order and bindposes. Derive the new rows from the clean input. Recheck your own outfit identity, edit revision and source geometry after any asynchronous work. Discard stale jobs.
3. Immediately before assigning the result call `BeginSwap(renderer, source, next)`. A null return means JointRig cannot verify the current handoff. Otherwise assign the mesh synchronously, then invoke the returned delegate once after success, on the same frame. A cancelled job can discard the delegate. It holds no lock and performs no pre-commit writes. If you revert a partial assignment, restore your own renderer state before returning.
4. The callback rechecks the destination and binding. If both pass, it retires the source record and invalidates the ownership cache. Normal pose processing rebuilds the new mesh. Keep the source alive until completion. Never invoke internal build methods from a hook.

When JointRig has not yet touched a clean mesh, normal editing before the first bind is sufficient. A failed handoff alone does not prove a mesh is clean. The copy protocol rejects shared meshes, unrecognized targets and a source that differs from the displayed mesh.

For custom hosiery, the classifier checks the original record for a `ct_socks` or `ct_panst` ancestor and thigh and lower-leg influences on the same side, each above 0.01 in the original weights. Renaming a mesh alone cannot establish eligibility.

The optional Studio adapter watches `MeshData.Clone` and `MeshHandle.Swap` only on the allowlisted FleshSqueeze builds in `src/Adapters/FleshSqueezeAdapter.cs`. Do not run a second adapter for those methods. A hook observes operations and cannot cancel an external editor's own writes.

### JointRigInterop v1

Check for `KK_KneeRig.JointRigInterop` on the loaded JointRig assembly. This type is available since 1.0.3. Use the Unity main thread for every call, subscription and unsubscription. Optional integrations can check for the type and the `ApiVersion` constant before enabling the bridge.

**Read the baseline.** Call `JointRigInterop.TryGetStockSkinSnapshot(smr, sourceMesh, out snapshot)` with the exact current source mesh. The call can fail during setup, loss of ownership, replacement or retirement. Skip that pass on failure. A display proxy may differ from the source. Cache only for the same renderer, mesh and binding generation.

- `StockSkinSnapshot` is immutable. `VertexCount`, `BindCount`, `SlotCount`, `Weight(v)`, `Bindpose(i)` and `CopyWeightsTo(buffer)` expose value data. Reuse your buffer. The first read copies stock rows and poses. Subsequent reads reuse that snapshot until a layout change, accepted external row edit or release.
- `Affected(v)` is a conservative per-vertex flag, including zero-strength rows. `Reserved(i)` marks leased or reserved indices including aliases and inactive slots. Neither reports the exact delta this frame. Read actual live weights if that distinction matters. Preserve your own stock transforms for recycled slots.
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
static void ReturnLoan(SkinnedMeshRenderer smr, Mesh loan, Mesh original)
{
    var finish = JointRigInterop.BeginBorrowedMeshReturn(smr, loan, original);
    if (finish == null) return;  // Keep the loan until it is safe to retry.
    smr.sharedMesh = original;
    if (smr.sharedMesh == original) finish();
}
```

Complete synchronously in the same frame on success only. Discard the callback on cancellation. A failed recheck leaves the foreign data untouched. Re-read bones and the active mesh before further edits. Keep the target readable, with the original bindposes and stock-compatible weights. Release all secondary references, including inactive renderers, once finished. The short return watch expires after 30 frames. The existing MeshHandoffV1 copy protocol remains available.

**Private baking renderers.** A disabled renderer on a GameObject with all HideAndDontSave flags is excluded from binding candidates and signatures when its mesh is absent or also has all those flags. It still participates in ownership and bone lifetime checks. Avoid sharing an actively edited source with a baking renderer.

**Other arm solvers.** Automatic clavicle correction can write shoulder and arm transforms late in a frame. If an external solver owns the same arm trajectory, disable automatic clavicle correction for that side and test the remaining joint corrections separately.

### C# integration examples

The examples use C# 4, `using UnityEngine` and `using KK_KneeRig`. Reference the matching game's JointRig assembly in a typed integration. For an optional integration, isolate the typed code until the assembly and required methods are available. Read the runtime `ApiVersion` field through reflection when checking compatibility. A C# `const` referenced directly can be inlined at compile time.

**Read weights into a caller-owned buffer.** Keep a separate buffer per binding. A failed read leaves any old buffer contents stale. The snapshot contains skinning data only. It does not include base vertices, posed vertices or a rest skeleton.

```csharp
static bool TryReadBaseline(SkinnedMeshRenderer smr, Mesh source,
                            ref BoneWeight[] buffer)
{
    StockSkinSnapshot snapshot;
    if (!JointRigInterop.TryGetStockSkinSnapshot(smr, source, out snapshot))
        return false;

    if (buffer == null || buffer.Length != snapshot.VertexCount)
        buffer = new BoneWeight[snapshot.VertexCount];
    snapshot.CopyWeightsTo(buffer);
    return true;
}
```

**Prepare and commit a replacement.** This example assumes a directly displayed source and a private copy with no other owner. Make a direct copy, call `TryPrepareCopy`, then perform the edit only on success. Preserve stock bindposes and derive the new weights from the cleaned copy. Revalidate your own job before calling `TryCommit`. Handoff checks can scan scene users, so run these at edit boundaries.

```csharp
static bool TryPrepareCopy(SkinnedMeshRenderer smr, Mesh source, Mesh copy)
{
    return smr != null && source != null && smr.sharedMesh == source
        && copy != null && copy != source
        && MeshHandoffV1.TryCleanCopy(source, copy);
}

static bool TryCommit(SkinnedMeshRenderer smr, Mesh source, Mesh edited)
{
    if (smr == null || source == null || edited == null ||
        smr.sharedMesh != source) return false;

    var finish = MeshHandoffV1.BeginSwap(smr, source, edited);
    if (finish == null) return false;

    smr.sharedMesh = edited;
    if (smr.sharedMesh != edited) return false;
    finish();
    return smr.sharedMesh == edited;
}
```

`TryCommit` reports the observed assignment only. The callback returns `void` and can decline a stale transition. Check the next normal pose update for a valid binding. If a setter throws or another plugin redirects the write, inspect the actual renderer before cleanup. Never destroy a mesh that might still be displayed.

**Invalidate cached data on notification.** Create one watcher per tracked pair, keep it alive, and call `Dispose` when the pair is replaced or the plugin unloads. This conservative example invalidates on every change for that pair. In a hot path use the flag table to distinguish changes to the stock baseline from live uploads.

```csharp
sealed class SkinWatch : System.IDisposable
{
    readonly SkinnedMeshRenderer renderer;
    readonly Mesh source;
    public bool Dirty { get; private set; }

    public SkinWatch(SkinnedMeshRenderer smr, Mesh mesh)
    {
        renderer = smr;
        source = mesh;
        JointRigInterop.Changed += OnChanged;
        Dirty = true;
    }

    void OnChanged(SkinChange change)
    {
        if (object.ReferenceEquals(change.Renderer, renderer) &&
            object.ReferenceEquals(change.Mesh, source))
            Dirty = true;
    }

    public void MarkRefreshed() { Dirty = false; }
    public void Dispose() { JointRigInterop.Changed -= OnChanged; }
}
```

Call `MarkRefreshed` only after a successful refresh. Independently detect replacement and Unity object destruction. A new binding can have a different renderer or mesh and therefore never match this watcher.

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

### Isolate a hip or thigh issue

Select the affected character and enable the relevant hip. Check for an individual override before using global configuration values. Record the effective settings, including clothing clearance. All three controls below range from 0.00 to 1.00 and default to 1.00.

| Panel control | Global key in `[rig]` | What changes at zero |
| --- | --- | --- |
| Hip contour | `HipJcmGain` | Resets the hip surface channels, including folds. Hip bones and posterior skin-weight transfer can remain active. |
| Hip fold | `HipFoldStrength` | Removes the extra `FoldFront` and `FoldWide` contributions after pose mixing. Leaves `FoldBack`, `FoldEarly`, `DeepFlex` and `AbdSmooth` unchanged. Requires nonzero Hip contour. |
| Thigh pull | `HipPullStrength` | Removes added forward and lateral weight transfer between the glute and upper thigh. Garments with matching influences can follow. Extension compression and contact compensation remain active. |

Keep Hip contour at 1.00 while testing the new sliders. Freeze a high lift, deep bend or side split. Change one slider at a time through 1.00, 0.50, 0.00 and back to 1.00. Compare the relevant channel weights and skin rows. Sum weights by **bone identity** across all four slots before comparing. Reordered slots can make an unchanged influence look different. Repeat in backward extension. The two new controls preserve volume protection and extension correction. Dynamic motion can still change baked vertices between frames.

Test **Reduce clothing clipping** separately. Compare the same outfit and pose with the affected hip disabled and then with JointRig disabled. A loose skirt can clip in the base pose even when the corrections are off.

### Triage a failed integration

1. **Capture the transition.** Start **Export dump** before editing or changing outfits. Correlate `MESH_WRITE` with the same renderer's old and new mesh IDs, frame, bone order and vertex count. Check the editor’s own history to determine whether the input already contained its last edit.
2. **Classify the input.** For a direct copy, check the rows and bindposes before editing. If the vertex count or order has already changed, restart from a verified clean input. Never truncate old rows, guess `KB_*` slots or force a private rebuild.
3. **Check ownership.** Include inactive renderers and `MeshFilter` users. With event history enabled, `HandoffSkipped` can report `Shared`, `Ownership`, `Layout`, `SourceChanged`, `NotDirectCopy`, `UnknownWeights` or `UnverifiedTarget`. Some rejected calls emit no record. `HandoffCopy` confirms only the cleaning step.
4. **Check the result.** Verify the destination on the next normal update. Bend, straighten and release. Compare against the editor's committed baseline with all unrelated edits preserved. If the effect grows on each pass, inspect whether the input already includes your last displacement. If a correction disappears after a swap, check whether the new binding is eligible before adjusting solver gains.
5. **Report the smallest reproduction.** Include the game, both plugin builds, the order of operations, observed IDs and a short trace. Separate verified results from hypotheses. Review the dump for character names, file paths and plugin details before sharing it.

**Trace limits.** During a panel recording, `MESH_WRITE` captures observed assignments to `SkinnedMeshRenderer.sharedMesh`. The assembly and method identify the immediate writer. A write alone does not establish the cause of a problem. Reflection, native calls and edits to the contents of an existing mesh can go unrecorded.

## 6. Source map

Search these symbols in `JointRig_1.0.4_source.zip` from the [1.0.4 release](https://github.com/EeEeX4/KK_JointRig/releases/tag/v1.0.4). These are internal implementation references. Integration does not require calling them.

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
| Hip fold | `src/Surface/HipJcmPsd.Fold.cs` | `FoldWeights`, `WriteFold` |
| Posterior skin weights | `src/Skin/HcSkin.cs` | `HcHipLegSkin`, `ApplyPosterior` |
| Borrowed meshes and cleanup | `src/Skin/SkinLifetime.cs` | `WatchReturn` |
| Studio adapter | `src/Adapters/FleshSqueezeAdapter.cs` | `Install`, `AlreadyPatched` |
