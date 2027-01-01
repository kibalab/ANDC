# ANDC for Unity

Adaptive Neural Data Compression (ANDC) is a compression model for real-time data streaming. Each update carries typed values or a humanoid pose in an independently decodable packet. Use C# to restore a frame or HLSL to read individual fields. Standard packets need no trained weights.

## Get started

In Unity 2022.3, open **Window > Package Manager > + > Add package from git URL**:

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.2.1
```

For a local install, extract the [package ZIP](https://github.com/kibalab/ANDC/releases/download/v0.2.1/com.kibalab.andc-0.2.1.zip) outside `Assets` and select its `package.json` with **Add package from disk**. If you use assembly definitions, reference `K13A.ANDC`.

1. In the package's **Samples** tab, import **Data Loopback**.
2. Attach `ANDCDataLoopback` to an active GameObject. Assign two different transforms in matching parent spaces.
3. Enter Play Mode. Move the source and change the controls. Inspect **Packet Bytes** and **Received** on the component.
4. Use **Measure Next 300 Frames** to collect packet sizes, timing and error statistics.

## Integrate

Use `K13A.ANDC`. Create an `ANDCSchema` in code or build a Data Profile and call `CreateSchema()`. Reuse an `ANDCStream`, input and output `ANDCFrame` instances and a byte buffer sized to `schema.MaxPacketSize`. Transmit only the length returned by a successful `TryEncode`. Pass that length to `TryDecode`.

- [Data guide and packet format](Documentation~/Data.md): policies, budgets, C# and HLSL, vector models and Compact layouts.
- [Humanoid guide](Documentation~/Humanoid.md): export training poses, train a model and run the **Local Loopback** sample on two matching rigs.
- [English manual](https://kibalab.github.io/ANDC/) · [한국어 문서](https://kibalab.github.io/ANDC/ko/) · [日本語ドキュメント](https://kibalab.github.io/ANDC/ja/) · [Report an issue](https://github.com/kibalab/ANDC/issues)

Training is optional. The package includes trainers in `Tools~` but no pretrained weights or motion captures. Distribute matching models and schemas separately from packets.

[C# API](https://kibalab.github.io/ANDC/csharp/) · [HLSL API](https://kibalab.github.io/ANDC/hlsl/) · [Benchmarks](https://kibalab.github.io/ANDC/benchmarks/) · [Troubleshooting](https://kibalab.github.io/ANDC/troubleshooting/) · [MIT](LICENSE.md)
