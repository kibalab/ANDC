# C# API

`using K13A.ANDC;`를 추가하고 예제를 메서드 안에 넣습니다. 필드 인덱스는 0부터 시작합니다. 한 스트림과 여기에 넘기는 프레임은 같은 스키마 인스턴스를 사용합니다. [송수신 예제](streaming.md)

## ANDCField / ANDCProfile {#definition}

```csharp
var field = new ANDCField("dimmers", FieldType.Float32Array, 128)
{
    policy = CompressionPolicy.ErrorBounded,
    minimum = 0f, maximum = 1f, tolerance = 0.002f
};
var schema = new ANDCSchema(DecoderTarget.Portable, field);
```

- `ANDCField(string key, FieldType type, int capacity = 1)`는 값 타입을 만듭니다. 기본값은 `Lossless`, `Component`, 범위 0~1, 허용 오차 0.001, `absoluteFloor` 0, `bits` 12, `model` 없음입니다. 용량은 타입 배열이면 원소 수, 텍스트와 원시 바이트면 바이트 수입니다. [정책과 단위](schema.md)
- `ANDCProfile.CreateSchema()`는 에셋에서 새 스키마를 만듭니다. 한 번 생성한 결과를 재사용하세요. 지원하지 않는 조합을 조정하거나 맞지 않는 모델을 제외할 수 있으므로 최종 필드를 확인하세요.

## ANDCSchema {#schema}

`new ANDCSchema(params ANDCField[] fields)`의 기본 대상은 `Cpu`입니다. 변경할 때는 첫 인수로 대상을 넘깁니다. 잘못된 정의는 생성 시 `ArgumentException`을 일으킬 수 있습니다. 원본 필드를 나중에 수정해도 스키마는 바뀌지 않습니다.

| 멤버 | 의미 |
| --- | --- |
| `Count`, `this[i]`, `IndexOf(key)` | 키를 미리 조회하고 −1이면 인덱스로 사용하지 않습니다. |
| `Target`, `Fingerprint` | 프로세스 사이는 64비트 지문으로 비교합니다. 한 스트림 안에서는 같은 객체를 사용합니다. |
| `FieldOffset(i)`, `FieldCapacity(i)`, `RawCapacity` | 패킷이 아닌 프레임 저장소의 오프셋과 크기입니다. 단위는 바이트입니다. |
| `MinPacketSize`, `MaxPacketSize` | 바이트 단위 하한과 할당 권장 크기입니다. 실제 길이만 전송합니다. |

`Compact(target, maxCorrections, fields)`와 `BoundedCompact(target, fields)`는 고정 구성용입니다. 매핑된 회전은 `ANDCVectorModel`을 넘겨 `CompactPose(model, maxCorrections, thresholdDegrees, target)` 또는 `BoundedPose(model, maxDegrees, target)`로 만듭니다. `IsCompact`, `IsBoundedCompact`, `MaxCorrections`로 확인하세요. [형식 차이](architecture.md#formats)

`FieldBits(i)`는 예산 조정 전 필드의 정밀도입니다. 전송 바이트 수가 아닙니다. 회전을 패킹할 때는 생략한 성분을 나타내는 2비트도 필요합니다.

## ANDCFrame {#frame}

| 호출 | 동작 |
| --- | --- |
| `Clear()`, `Remove(i)`, `Has(i)` | 전체 또는 개별 필드의 존재 표시를 지우거나 확인합니다. 빈 배열은 존재합니다. |
| `TrySet<T>(i, value)`, `TryGet<T>(i, out value)` | 선언과 같은 unmanaged 단일 값만 사용합니다. 숫자 변환은 없습니다. |
| `TrySetArray<T>`, `TryGetArray<T>` | `T[]` 또는 `ReadOnlySpan<T>`에서 복사합니다. 읽은 뷰를 보관하려면 수정하거나 다시 디코딩하기 전에 복사합니다. |
| `TrySetBytes(i, bytes)`, `Bytes(i)` | 직렬화된 필드 데이터를 검증합니다. 누락과 빈 값은 `Has`로 구분합니다. |
| `TrySetString` / `GetString`, `TrySetStrings` / `GetStrings` | UTF-8입니다. null 문자열은 빈 값으로 처리하고 null 배열은 거부합니다. 읽을 때 메모리를 할당할 수 있습니다. |

## ANDCStream {#stream}

아래는 호출 형식입니다. 짧은 인코딩 오버로드는 버퍼 전체 크기를 예산으로 씁니다.

```text
bool TryEncode(ANDCFrame source, byte[] packet, out int written)
bool TryEncode(ANDCFrame source, byte[] packet, int offset, int budget, out int written)
bool TryDecode(byte[] packet, int length, ANDCFrame destination)
bool TryDecode(byte[] packet, int offset, int length, ANDCFrame destination)
```

오프셋과 길이는 바이트 단위입니다. 인코딩 실패 시 false와 길이 0을 반환하므로 이전 버퍼를 보내지 마세요. 디코딩 실패 시 직전 프레임이 유지됩니다. 성공하면 포함된 필드만 덮는 게 아니라 프레임 전체를 교체합니다. 오차 제한 포즈의 `Search` 기본값은 `PoseSearch.Adaptive`입니다.

**Compact/2 예측기(0.3.0).** `BoundedCompact` 또는 `BoundedPose`로 만든 스키마에서 `WithAlternatives(params ANDCVectorModel[] models)`를 한 번 호출합니다. 반환된 새 스키마의 0번은 기본 모델이고 서로 다른 대안 1~3개가 뒤따릅니다. 이 스키마로 두 프레임과 스트림을 생성하세요. `0 <= i < schema.CandidateCount` 범위에서 송수신 측을 비교할 때는 순번 대신 `schema.Candidate(i).Fingerprint`를 사용합니다. [예제와 일치 조건](models.md#model-selection)

- `SelectionInterval`의 기본값은 1로, 인코딩할 때마다 탐색합니다. 30이면 이후 인코딩이 최대 29회 성공할 때까지 선택한 모델을 재사용합니다. 바이트 예산을 넘으면 즉시 다시 탐색합니다.
- `LastCandidate`는 Compact 인코딩 또는 디코딩 성공 직후에만 읽으세요. 초기값은 −1이며 실패 시 새 후보를 나타내지 않습니다.
- `QuantizeCorrections`는 기본 모델의 설정으로 초기화됩니다. 송신 스트림에서 바꾸면 모든 후보에 적용됩니다. [숫자 보정값을 8비트로 저장](packets.md#numeric-corrections)하는 옵션이며 회전 정밀도에는 영향을 주지 않습니다. 먼저 수신기를 업데이트하세요.

## ANDCAnalyzer {#analyzer}

`Measure(frame, budget = 65535)`는 왕복 검사를 실행합니다. `Savings`(비율), `MaxPacketBytes`, `EncodeMicroseconds`, `DecodeMicroseconds`를 해석하기 전에 `Frames`와 `Rejected`를 함께 확인하세요. 필드별로 `analyzer[i].PeakError`, `Violations`, `Blocks(mode)`를 확인합니다. [별도 측정](measurement.md)에서 사용하세요.
