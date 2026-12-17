# TNMC | Trans Neural Motion Compression

An experimental, transport-independent Unity package for compressing Humanoid poses.
Train a model on your own motion clips, send one fixed-size byte array per pose,
then decode the pose with C# or HLSL. No TSMP, VRChat SDK or neural runtime is required.

- [Install, train and run a loopback](Packages/com.kibalab.tnmc/README.md)
- [Validation project and measurements](Validation~/README.md)

The runtime is for Unity C#, not UdonSharp. The package does not supply a
network transport, cross-rig retargeting, or pretrained motion data.
