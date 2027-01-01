# 첫 패킷 만들기

## 설치 {#install-the-package}

Unity 2022.3에서 **Window > Package Manager**를 열고 **+ > Add package from git URL**에 다음 주소를 입력합니다.

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.2.1
```

또는 [패키지 ZIP](https://github.com/kibalab/ANDC/releases/download/v0.2.1/com.kibalab.andc-0.2.1.zip)을 `Assets` 바깥의 유지할 폴더에 풀고 **Add package from disk**에서 `package.json`을 선택합니다. 한 프로젝트에서는 두 방법 중 하나만 사용하세요.

런타임에는 Unity 애니메이션 모듈과 리틀 엔디언 환경이 필요합니다. 자체 어셈블리 정의를 쓰는 경우 `K13A.ANDC` 참조를 추가합니다. 네임스페이스도 같은 이름입니다. Python은 모델을 학습할 때만 필요합니다.

## 압축하고 다시 읽기 {#run-a-round-trip}

`ChannelLoopback.cs` 파일을 만들고 활성 GameObject에 붙여 Play Mode로 실행합니다. 일련번호는 정확히 보존하고, 0부터 1 사이의 채널값은 각각 최대 0.002의 오차를 허용합니다.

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

콘솔에서 `Sequence 42: 93 B`와 0.002 미만의 최대 오차를 확인합니다. `B`는 바이트입니다. 원본 260 B는 일련번호 4 B와 채널값 256 B의 합입니다. 헤더를 포함한 계산은 [패킷 구성](packets.md)에서 확인할 수 있습니다.

## 입력 바꿔 보기 {#change-the-input}

채널값을 초기화하는 반복문을 지우면 64개의 0을 상수 블록 하나로 기록합니다. 다시 반복문을 넣고 그 아래에 `levels[0] = 1.5f;`를 추가해 보세요. 같은 스키마라도 한 값이 범위를 벗어나면 이 블록을 정확하게 표현할 다른 방법이 필요합니다. [인코더가 모드를 고르는 기준](compression.md)을 참고하세요.

매 프레임 실행하려면 패키지 **Samples** 탭에서 **Data Loopback**을 가져옵니다. GameObject에 `ANDCDataLoopback`을 붙이고 부모 좌표계가 일치하는 서로 다른 Transform을 지정합니다. Play Mode에서 원본을 움직이면 대상의 로컬 위치와 회전이 바뀝니다. **Measure Next 300 Frames**는 [측정](measurement.md)을 위해 압축과 복원을 한 번 더 실행하므로 실제 프레임 비용을 잴 때는 끄세요.
