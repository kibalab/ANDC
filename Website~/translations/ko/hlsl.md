# HLSL API

## ANDCData.cginc {#data}

표준·Compact 패킷은 셰이더 모델 4.0 이상에서 읽습니다. `ANDCShaderLayout.Create(schema)`로 레이아웃을 한 번 생성하고 사용을 마치면 반환된 텍스처를 직접 해제합니다. [머티리얼 설정](shaders.md#bind-the-layout-and-packet)

```hlsl
#include "Packages/com.kibalab.andc/Shaders/ANDCData.cginc"
```

```text
bool ANDCTryOpen(uint2 origin, uint bytes, out ANDCView v);
bool ANDCCheckCrc(ANDCView v);
bool ANDCTryField(ANDCView v, uint field, out ANDCFieldView f);
bool ANDCTryReadBits(ANDCFieldView f, uint element, out uint4 result);
bool ANDCTryRead(ANDCFieldView f, uint element, out float4 value);
```

위 선언은 참조용입니다. 파일만 포함하고 함수를 재선언하지 마세요. 반환값이 true일 때만 출력을 사용합니다.

| 함수 | 입력과 결과 |
| --- | --- |
| `ANDCTryOpen` | 시작 픽셀과 패딩을 제외한 실제 바이트 길이를 받습니다. 헤더와 레이아웃을 검사하며 CRC는 별도입니다. `v.count`는 스키마의 필드 수입니다. |
| `ANDCCheckCrc` | 결과를 사용하기 전에 열린 패킷의 CRC를 확인합니다. 동일한 바이트에 한해서만 검증 결과를 재사용하세요. |
| `ANDCTryField` | 해시가 아닌 0부터 시작하는 스키마 인덱스를 넘깁니다. 누락과 값 0은 다릅니다. 접근 전에 `f.count`를 검사합니다. |
| `ANDCTryReadBits` | 바이트 오프셋이 아닌 원소 번호로 복원된 비트를 읽습니다. 부호 있는 Int32는 `asint(result.x)`로 정확히 읽습니다. |
| `ANDCTryRead` | 단일 값의 원소 번호는 0입니다. 실수는 x, 벡터는 각 성분, 회전은 xyzw입니다. 큰 정수 ID는 float 변환 시 반올림될 수 있습니다. |

저장소를 바꾸려면 파일을 포함하기 전에 `ANDC_WORD(origin, word)`를 정의해 4바이트마다 리틀 엔디언 `uint` 하나를 반환하세요. 패스 중에는 바이트와 레이아웃을 바꾸지 않습니다.

[여러 예측기](models.md#model-selection)를 쓸 때는 `Candidate(0)` 대신 전체 후보가 담긴 GPU 스키마를 `Create`에 넘깁니다. 후보 구성이 바뀌면 레이아웃 텍스처를 다시 생성하세요. `ANDCTryOpen`은 패킷 지문으로 레이아웃을 선택합니다. 알 수 없는 지문이면 실패하므로 기본 모델로 재해석하지 마세요. [제어값 28](packets.md#numeric-corrections)을 송신하기 전에 include를 갱신하고 셰이더를 다시 빌드하세요.

93 B 패킷이 첫 행의 시작에 있다면 RGBA 픽셀 24개를 준비하고 `uint2(0, 0), 93u`를 넘깁니다. `ANDCTryOpen`에 0을 넘겨도 예제 머티리얼처럼 길이를 추론하지 않습니다. 기본 로더는 x 방향으로만 읽습니다.

## ANDC.cginc {#pose}

```hlsl
#include "Packages/com.kibalab.andc/Shaders/ANDC.cginc"
```

```text
bool ANDCMatches(uint bytes);
bool ANDCReadRoot(out float3 position, out float4 rotation);
bool ANDCReadJoint(uint index, out uint boneId, out float4 rotation);
```

전용 AND1/AND2 패킷은 먼저 `ANDCMatches`로 형식·모델 식별자·크기·구조를 검사합니다. 페이로드 CRC 검사는 아닙니다. Hips를 읽고 `ANDCReadJoint`에 **모델의 관절 인덱스**를 넘깁니다. 반환된 `boneId`는 그 인덱스가 아니라 대응하는 Humanoid ID입니다. `ANDC_LOAD4(i)`를 직접 정의할 때는 정수 하나가 아니라 바이트 값 네 개(0~255)를 반환합니다. [포즈 텍스처 예제](shaders.md#dedicated-pose-format)

읽기에 실패하면 반환된 값을 사용하지 마세요. 항등 회전 `(0,0,0,1)`은 유효하지만 `(0,0,0,0)`은 아닙니다.
