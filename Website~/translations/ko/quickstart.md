# 첫 패킷 만들기

## 설치 {#install-the-package}

Unity 2022.3에서 **Window > Package Manager**를 열고 **+ > Add package from git URL**에 다음 주소를 입력합니다.

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.4.0
```

또는 [패키지 ZIP](https://github.com/kibalab/ANDC/releases/download/v0.4.0/com.kibalab.andc-0.4.0.zip)을 `Assets` 바깥의 유지할 폴더에 풀고 **Add package from disk**에서 `package.json`을 선택합니다. 한 프로젝트에서는 두 방법 중 하나만 사용하세요.

런타임에는 Unity 애니메이션 모듈과 리틀 엔디언 환경이 필요합니다. 자체 어셈블리 정의를 쓰는 경우 `K13A.ANDC` 참조를 추가합니다. 네임스페이스도 같은 이름입니다. Python은 모델을 학습할 때만 필요합니다.

## 압축하고 다시 읽기 {#run-a-round-trip}

`Assets/ChannelLoopback.cs`에 아래 코드 전체를 저장합니다. 컴파일이 끝나면 활성 GameObject에 `ChannelLoopback`을 붙이고 재생합니다. 일련번호는 정확히 보존하고, 0부터 1 사이의 채널값은 각각 최대 0.002의 오차를 허용합니다.

```csharp
using K13A.ANDC;
using UnityEngine;

public sealed class ChannelLoopback : MonoBehaviour
{
    void Start()
    {
        var schema = new ANDCSchema(DecoderTarget.Portable,
            new ANDCField("sequence", FieldType.Int32),
            new ANDCField("levels", FieldType.Float32Array, 64)
            {
                policy = CompressionPolicy.ErrorBounded,
                tolerance = 0.002f
            });

        var stream = new ANDCStream(schema);
        var source = new ANDCFrame(schema);
        var result = new ANDCFrame(schema);
        var packet = new byte[schema.MaxPacketSize];
        var levels = new float[64];
        for (int i = 0; i < levels.Length; i++)
            levels[i] = i / 63f;

        if (!source.TrySet(0, 42) || !source.TrySetArray(1, levels) ||
            !stream.TryEncode(source, packet, out int size) ||
            !stream.TryDecode(packet, size, result) ||
            !result.TryGet(0, out int sequence) ||
            !result.TryGetArray<float>(1, out var decoded) ||
            decoded.Length != levels.Length)
        {
            Debug.LogError("ANDC round trip failed");
            return;
        }

        float peak = 0;
        for (int i = 0; i < levels.Length; i++)
            peak = Mathf.Max(peak, Mathf.Abs(levels[i] - decoded[i]));
        Debug.Log($"Sequence {sequence}: {size} B, peak error {peak:F6}");
    }
}
```

콘솔에서 다음 출력을 확인합니다.

```text
Sequence 42: 93 B, peak error 0.001867
```

압축 전에는 일련번호가 4바이트, 채널값이 256바이트입니다. [93 B 패킷](packets.md#trace-the-93-b-example)에는 헤더와 CRC도 들어 있습니다.

## 입력 바꿔 보기 {#change-the-input}

테스트마다 재생을 멈추고 코드를 바꾼 뒤 다시 실행합니다. `levels`를 채우는 반복문을 지우면 값 64개가 모두 0이 되어 전체 패킷은 **33 B**입니다. 반복문을 복원하고 바로 뒤에 `levels[0] = 1.5f;`를 추가하면 **285 B**가 됩니다. 기본 범위를 벗어나면 이 예제에서는 [배열 전체를 원본 실수로 기록](compression.md)합니다.

## 모델 없이 Data Loopback 실행하기 {#data-loopback}

연속 동작을 보려면 **Package Manager > ANDC > Samples**에서 **Data Loopback**을 가져옵니다. GameObject에 `ANDCDataLoopback`을 붙이고, 부모 좌표계가 일치하는 서로 다른 Transform을 **Source**와 **Destination**에 지정하세요. 재생 중 원본을 움직이고 돌리면 대상의 로컬 위치와 회전이 바뀝니다. 스케일은 바뀌지 않습니다. 재생 중 컴포넌트 메뉴에서 **Measure Next 300 Frames**를 실행하면 [측정](measurement.md)을 위해 매번 압축과 복원을 한 번 더 수행합니다.
