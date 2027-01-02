# 셰이더 디코딩

표준·Compact 패킷을 셰이더에서 읽을 때는 `Gpu`와 `ANDCData.cginc`를 사용합니다. 표준 패킷은 `Portable`도 지원합니다. `Cpu`는 셰이더가 읽지 못하는 모드를 선택할 수 있습니다. AND1/AND2 전용 포즈에는 [다른 파일](#dedicated-pose-format)을 사용하세요.

## 레이아웃과 패킷 연결하기 {#bind-the-layout-and-packet}

[`ChannelLoopback.Start`](quickstart.md#run-a-round-trip)의 원래 등간격 입력을 사용합니다. CPU 결과를 출력한 다음 아래 코드를 넣고 부동소수점 렌더 텍스처를 지원하는 Unity 에디터에서 실행하세요. 같은 `packet`을 오프셋 0부터 한 번 읽습니다.

```csharp
var material = new Material(Shader.Find("ANDC/Read Field"));
var layout = ANDCShaderLayout.Create(schema);
int width = (schema.MaxPacketSize + 3) / 4;
var texture = new Texture2D(width, 1, TextureFormat.RGBA32, false, true)
{
    filterMode = FilterMode.Point,
    wrapMode = TextureWrapMode.Clamp
};
var upload = new byte[width * 4];
material.SetTexture("_ANDCSchema", layout);
material.SetTexture("_ANDCPacket", texture);

System.Buffer.BlockCopy(packet, 0, upload, 0, size);
texture.LoadRawTextureData(upload);
texture.Apply(false, false);
material.SetInteger("_PacketBytes", size);
material.SetInteger("_Field", 1);
var target = RenderTexture.GetTemporary(64, 1, 0, RenderTextureFormat.ARGBFloat,
    RenderTextureReadWrite.Linear);
var pixels = new Texture2D(64, 1, TextureFormat.RGBAFloat, false, true);
var previous = RenderTexture.active;
try
{
    Graphics.Blit(null, target, material);
    RenderTexture.active = target;
    pixels.ReadPixels(new Rect(0, 0, 64, 1), 0, 0);
    float gpuPeak = 0f;
    for (int i = 0; i < 64; i++)
        gpuPeak = Mathf.Max(gpuPeak, Mathf.Abs(pixels.GetPixel(i, 0).r - levels[i]));
    Debug.Log($"GPU peak error {gpuPeak:F6}");
}
finally
{
    RenderTexture.active = previous;
    RenderTexture.ReleaseTemporary(target);
    Destroy(pixels);
    Destroy(texture);
    Destroy(layout);
    Destroy(material);
}
```

D3D11에서 `GPU peak error 0.001867`이 나왔습니다. 0번 픽셀은 0, 63번은 1입니다. 모두 0이라면 필드 1이 있는지, 버퍼 용량 대신 `size`를 전달했는지 확인합니다. 외부 패킷은 먼저 `_Field`를 −1로 설정하고 1 × 1 텍스처에 Blit합니다. 빨간 채널이 1이면 헤더와 CRC 검사를 통과한 것입니다. `_Field`를 1로 되돌리고 64 × 1 타깃에 다시 Blit합니다.

연속으로 읽을 때는 머티리얼과 레이아웃, 텍스처를 재사용합니다. 밉맵 없이 선형 RGBA 순서로 올리고 패딩을 뺀 길이를 넘기세요. `_PacketBytes = 0`으로 길이를 추론하는 기능은 예제 셰이더의 표준 패킷에만 해당합니다. 다른 셰이더에 넘길 때는 매 프레임 `ReadPixels`를 호출할 필요가 없습니다. Player 빌드에는 머티리얼을 직렬화 필드에 연결해 셰이더를 포함하세요.

## HLSL에서 원소 하나 읽기 {#read-one-element-in-hlsl}

HLSL 프로그램 안에 다음 코드를 넣습니다. 미리 검증한 패킷의 길이와 원소 인덱스를 `ReadLevel`에 전달합니다. 값을 읽지 못한 경우와 정상적으로 0을 읽은 경우를 반환값으로 구분합니다.

```hlsl
#pragma target 4.0
#include "Packages/com.kibalab.andc/Shaders/ANDCData.cginc"

bool ReadLevel(uint byteCount, uint index, out float level)
{
    level = 0.0;
    ANDCView packet;
    ANDCFieldView field;
    float4 decoded;
    if (!ANDCTryOpen(uint2(0, 0), byteCount, packet)) return false;
    if (!ANDCTryField(packet, 1u, field)) return false;
    if (!ANDCTryRead(field, index, decoded)) return false;
    level = decoded.x;
    return true;
}
```

| 함수 | 동작 |
| --- | --- |
| `ANDCTryOpen` | 레이아웃 식별자와 길이, 헤더의 구조적 제약을 검사합니다. 시작점은 픽셀 좌표입니다. CRC는 검사하지 않습니다. |
| `ANDCCheckCrc` | 패킷 전체를 검사합니다. 정점마다 반복하지 말고 재사용 전에 한 번만 검증하세요. 예제 셰이더에서는 `_Field = -1`로 선택합니다. |
| `ANDCTryField` | 0부터 시작하는 스키마 인덱스로 존재하는 필드를 찾습니다. 읽기 전에 결과를 확인하세요. |
| `ANDCTryRead` | 원소 하나를 `float4`로 복원합니다. 큰 정수는 정밀도가 낮아질 수 있습니다. |
| `ANDCTryReadBits` | `uint4` 성분을 돌려줍니다. 정수와 실수 비트, UTF-8 바이트를 정확히 읽을 때 사용합니다. 글자 단위가 아닙니다. |

다른 버퍼에서 읽으려면 파일을 포함하기 전에 `ANDC_WORD(origin, word)`를 정의하고 리틀 엔디언 32비트 워드 하나를 반환합니다. 레이아웃 텍스처는 그대로 연결해야 합니다. 여러 정점이 같은 예측값을 참조한다면 정점마다 모델을 평가하기보다 한 번 복원한 텍스처를 재사용하세요.

## 전용 포즈 포맷 {#dedicated-pose-format}

`ANDC/Decode Pose`와 `ANDC.cginc`는 Compact가 아닌 전용 AND1/AND2 패킷용입니다. `model.DecoderTexture`를 `_ANDCWeights`에 연결하고 폭 `model.JointCount + 2`, 높이 1인 선형 `ARGBFloat` 타깃에 Blit합니다. 픽셀 0은 Hips 위치와 w의 유효성 플래그, 픽셀 1은 Hips 회전, 픽셀 2 + i는 i번째 관절의 로컬 회전입니다. 출력은 변형된 정점이 아니라 로컬 변환 데이터입니다.

`CompactPose`가 아닌 **전용** `ANDCCodec`과 함께 사용합니다. 임포트한 `ANDCModel model`에 대해 다음 버퍼를 한 번만 준비합니다.

`material`은 **ANDC/Decode Pose** 머티리얼입니다. `hipsPosition`과 `hipsRotation`은 Hips의 로컬 값이고 `rotations`는 [리그 예제](poses.md#use-the-stream-directly)의 `Quaternion[]`입니다.

```csharp
var codec = new ANDCCodec(model);
var bytes = new byte[model.PacketSize];
var input = new Texture2D(bytes.Length / 4, 1, TextureFormat.RGBA32, false, true)
{
    filterMode = FilterMode.Point
};
var output = new RenderTexture(model.JointCount + 2, 1, 0,
    RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
output.filterMode = FilterMode.Point;
material.SetTexture("_ANDCWeights", model.DecoderTexture);
```

매번 `model.Joint(i)` 순서대로 관절별 로컬 회전을 하나씩 넘깁니다. 셰이더는 행 너비로 바이트 길이를 계산하므로 버퍼 너비를 고정하고 남은 보정 슬롯을 0으로 채웁니다.

```csharp
if (codec.TryEncode(hipsPosition, hipsRotation, rotations, bytes, out int used))
{
    System.Array.Clear(bytes, used, bytes.Length - used);
    input.LoadRawTextureData(bytes);
    input.Apply(false, false);
    Graphics.Blit(input, output, material);
}
```

수신한 바이트는 패딩 전에 무결성과 길이를 확인하세요. 유효 표시가 없거나 유한하지 않은 성분 또는 영 쿼터니언이 있으면 정상 포즈를 덮어쓰지 마세요. 종료 시 `output`을 Release한 후 파괴하고 `input`도 파괴합니다. 가중치는 모델 소유입니다. [HLSL 함수](hlsl.md#pose)
