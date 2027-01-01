# 셰이더 디코딩

표준 또는 Compact 패킷에는 `DecoderTarget.Gpu` 또는 `Portable`과 `ANDCData.cginc`를 사용합니다. `Cpu` 스키마에는 셰이더가 읽을 수 없는 순차 압축 모드가 포함될 수 있습니다. Portable은 표준 패킷에서만 사용할 수 있습니다.

## 레이아웃과 패킷 연결하기 {#bind-the-layout-and-packet}

[첫 예제](quickstart.md)의 스키마와 **ANDC/Read Field** 셰이더를 사용하는 머티리얼을 준비합니다. 텍스처는 한 번만 생성합니다. 계산한 폭이 `SystemInfo.maxTextureSize` 이하인지 확인하세요.

```csharp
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
```

인코딩에 성공하면 패킷과 **실제 길이**를 전달합니다. 처음 네 바이트가 첫 픽셀의 RGBA 순서로 들어갑니다. 선형 색상으로 설정하고 밉맵과 텍스처 압축을 사용하지 않습니다. 패딩은 텍스처를 채우는 용도이며 패킷에 포함되지 않습니다.

```csharp
System.Buffer.BlockCopy(packet, 0, upload, 0, size);
texture.LoadRawTextureData(upload);
texture.Apply(false, false);
material.SetInteger("_PacketBytes", size);
material.SetInteger("_Field", 1);
```

이 머티리얼로 64 × 1 부동소수점 렌더 타깃에 Blit합니다. x번째 픽셀은 필드 1의 x번째 원소를 읽으므로 빨간 채널이 `x / 63`에 가까워야 합니다. `_PacketBytes = 0`은 헤더에 길이가 있는 표준 레이아웃에서만 허용됩니다. 종료 시 런타임 텍스처를 해제하고 스키마나 모델을 바꾸면 레이아웃을 다시 생성하세요.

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
