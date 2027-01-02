# ANDC for Unity

Adaptive Neural Data Compression (ANDC) is a compression model for real-time data streaming. Each update carries typed values or a humanoid pose in an independently decodable packet. Use C# to restore a frame or HLSL to read individual fields. Standard packets need no trained weights.

## Get started

In Unity 2022.3, open **Window > Package Manager > + > Add package from git URL**:

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.4.0
```

For a local install, extract the [package ZIP](https://github.com/kibalab/ANDC/releases/download/v0.4.0/com.kibalab.andc-0.4.0.zip) outside `Assets` and select its `package.json` with **Add package from disk**. If you use assembly definitions, reference `K13A.ANDC`.

1. In the package's **Samples** tab, import **Data Loopback**.
2. Attach `ANDCDataLoopback` to an active GameObject. Assign two different transforms in matching parent spaces.
3. Enter Play Mode. Move the source and change the controls. Inspect **Packet Bytes** and **Received** on the component.
4. Use **Measure Next 300 Frames** to collect packet sizes, timing and error statistics.

## Integrate

Use `K13A.ANDC`. Create an `ANDCSchema` in code or build a Data Profile and call `CreateSchema()`. Reuse an `ANDCStream`, input and output `ANDCFrame` instances and a byte buffer sized to `schema.MaxPacketSize`. Transmit only the length returned by a successful `TryEncode`. Pass that length to `TryDecode`.

- [Data guide and packet format](Documentation~/Data.md): policies, budgets, C# and HLSL, vector models and Compact layouts.
- [Humanoid guide](Documentation~/Humanoid.md): export training poses, train a model and run the **Local Loopback** sample on two matching rigs.
- [English manual](https://kibalab.github.io/ANDC/) · [한국어 문서](https://kibalab.github.io/ANDC/ko/) · [日本語ドキュメント](https://kibalab.github.io/ANDC/ja/) · [Report an issue](https://github.com/kibalab/ANDC/issues)

## Bundled models

Use the assets in `Models/` directly. Both endpoints need the same model and schema. No training runs during import.

- Humanoid: start with **Extended128** or compare **Linear128** and **Calibrated128**. Assign the main asset to **Model** on both rigs. All require Hips plus 51 mapped bones, including Upper Chest, toes and fingers. **Dance64** is for fixed 96-byte AND1 packets only.
- Numeric arrays: **Lights** expects 128 smoothly varying levels, **RepeatedLights** expects eight controls repeated 16 times and **Shapes** expects 64 correlated controls. These are synthetic examples, not predictors trained on a performance or an ARKit channel list.

[Setup and prediction check](https://kibalab.github.io/ANDC/models/). For your own recordings, the trainers are in `Tools~`. No source clips or rigs are included.

[C# API](https://kibalab.github.io/ANDC/csharp/) · [HLSL API](https://kibalab.github.io/ANDC/hlsl/) · [Benchmarks](https://kibalab.github.io/ANDC/benchmarks/) · [Troubleshooting](https://kibalab.github.io/ANDC/troubleshooting/) · [MIT](LICENSE.md)
