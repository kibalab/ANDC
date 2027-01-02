# Humanoid poses

Use an `AND2` model such as the [bundled Extended128](models.md#choose-model) to encode Hips local position and rotation plus the local rotations of the mapped non-Hips joints. A character's scene root, scale, morph targets and constraints are not part of this pose. Send additional values in a separate schema when needed.

## Bind two rigs {#bind-two-rigs}

Bring your own character and animation clip. For **Extended128**, map Hips plus all 51 other Humanoid bones except eyes and jaw, including Upper Chest, toes and every finger joint.

1. Import **Local Loopback** under **Package Manager > ANDC > Samples**. Place two copies of the same Humanoid rig side by side. Keep local axes, hierarchy and proportions identical. Expose the bones if **Optimize Game Objects** hides them.
2. For this sample, add `ANDCHumanoid` to each Animator root and drag the **same** [main pose asset](models.md#model-formats) to **Model** on both. Do not select its Vector subasset or a second copy of the file. Animate only the source. A receiver Animator that writes the same bones can overwrite the restored pose.
3. Add `ANDCLoopback` to an active GameObject. Set **Sender** and **Receiver** to the two components. Match the layout below and press Play. The receiver should follow the animated bones while its scene root stays put. Check **Last Packet** on the sender. If it stays at zero, check the Avatar and mapped bones with `Bind()`.

| Layout | Use when | Match at both ends |
| --- | --- | --- |
| Dedicated AND1 / AND2 | Existing applications using `ANDCCodec` | Model, Compact Layout off |
| Compact/1 | Small fixed layout, occasional larger errors acceptable | Compact Layout on, Bounded Error off, same correction settings |
| Compact/2 | Every accepted joint must meet a local angle limit | Also enable Bounded Error and match Max Error (degrees) |

Compact/1 uses up to eight correction slots. Its threshold triggers a correction when a slot is available; it does **not** cap error. Compact/2 reconstructs and checks the candidate. It can correct residuals, replace individual joints, pack the whole array or store raw values. A local angle limit cannot ensure hand or foot contact.

## Use the stream directly {#use-the-stream-directly}

In C# (`K13A.ANDC` and `UnityEngine`), initialize once with an imported AND2 `ANDCModel model` and a valid Humanoid `Animator animator`. Cache the transforms again if the Avatar changes.

```csharp
var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
var bones = new Transform[model.JointCount];
var rotations = new Quaternion[bones.Length];
for (int i = 0; i < bones.Length; i++)
{
    bones[i] = animator.GetBoneTransform(model.Joint(i));
    if (bones[i] == null)
        throw new System.InvalidOperationException(model.Joint(i).ToString());
}

var schema = ANDCSchema.BoundedPose(model.VectorModel, 0.25f);
var encoder = new ANDCStream(schema) { Search = PoseSearch.Adaptive };
var pose = new ANDCFrame(schema);
var buffer = new byte[schema.MaxPacketSize];
```

After animation, fill exactly `model.JointCount` entries. Implement `Send(byte[], int)` in your application. For asynchronous sends, copy the used bytes before reusing the buffer.

```csharp
for (int i = 0; i < bones.Length; i++)
    rotations[i] = bones[i].localRotation;

if (pose.TrySet(0, hips.localPosition) &&
    pose.TrySet(1, hips.localRotation) &&
    pose.TrySetArray(2, rotations) &&
    encoder.TryEncode(pose, buffer, out int size))
{
    Send(buffer, size);
}
```

On receive use [TryDecode](streaming.md), read fields 0 and 1 as `Vector3` and `Quaternion`, and field 2 with `TryGetArray<Quaternion>`. On components use `sender.TryEncode(buffer, out int size)` and `receiver.TryApply(buffer, size)`. The one-argument overloads reject Compact layouts.

## Set a byte limit {#set-a-byte-limit}

Allocate `sender.MaxPacketSize` bytes. Leave **Packet Limit (B)** at zero. A 51-joint bounded pose may require 857 B: 9 B prefix, 28 B raw Hips, 816 B for joints and 4 B CRC. The model's training budget does not cover this case.

For a hard limit set `byteBudget` on the bounded component or supply the budget to `TryEncode`. Count `RejectedFrames` alongside `LastEncodedBytes`. Do not resend the previous contents when encoding fails.

| `PoseSearch` | Strategy for bounded rotations |
| --- | --- |
| `Adaptive` | Choose one schedule from the current coefficients, model and available space. |
| `FitBudget` | Try schedules until one fits. A linear model can also refine the standard candidate. |
| `Smallest` | Compare lengths across the four unrefined schedules. More work than a single choice. |
| `Standard`, `Compact`, `Lean`, `Fine` | Force the model widths, reduce the last eight groups, reduce all groups, or increase all groups, respectively. |

Changing the search is sender-only. Changing the model or angle limit requires a new shared layout. Before using joint-level replacements, update readers and recompile [shaders](shaders.md): pre-0.2.0 Compact/2 readers can reject control bit 7.

[Read a dedicated pose in a shader](shaders.md#dedicated-pose-format)
