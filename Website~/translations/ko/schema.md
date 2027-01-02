# 필드와 오차 한도

## 양쪽에서 공유할 규칙 정하기 {#define-the-shared-contract}

**Create > ANDC > Data Profile**로 에셋을 만들어 `profile.CreateSchema()`를 호출하거나, `new ANDCSchema(target, ...)`에 `ANDCField`를 순서대로 전달합니다. 프로필 에셋의 기본값은 `Portable`이며 타깃을 생략한 C# 생성자의 기본값은 `Cpu`입니다. 둘을 바꿔 쓸 때는 타깃을 명시하세요.

| 타깃 | 읽을 수 있는 환경 | 가변 블록에 허용되는 표현 |
| --- | --- | --- |
| `Portable` | C#, HLSL | 원본, 상수, 비트 패킹, 정수 범위, 팔레트 |
| `Gpu` | C#, HLSL | Portable에 희소 배열과 모델 예측 추가 |
| `Cpu` | C# | Gpu에 연속 구간, 정수 차분, LZ4 추가 |

타깃은 인코더가 사용할 수 있는 표현을 제한합니다. `Gpu`를 선택해도 인코딩은 CPU에서 실행합니다.

필드는 1~256개이며 키는 공백만으로 구성할 수 없습니다. 키는 서수 비교(ordinal)로 대소문자를 구분하며 중복될 수 없습니다. 타깃, 필드의 순서와 정의, 패킷 레이아웃, 참조하는 모델의 지문으로 스키마 지문을 계산합니다. 이름이 그대로여도 순서가 바뀌면 다른 스키마입니다. 양쪽의 `schema.Fingerprint`를 비교하고 스키마를 바꿀 때는 셰이더 레이아웃도 다시 만드세요.

## 타입과 용량 {#choose-a-field}

| ID와 `FieldType` | 입력 | 용량 단위 |
| --- | --- | --- |
| 1 `Bool`, 2 `Int32`, 3 `Float32` | `bool`, `int`, `float` | 값 1개 |
| 4 `Vector2`, 5 `Vector3`, 6 `Quaternion` | 해당 Unity 타입 | 값 1개 |
| 7 `UTF8String`, 8 `RawBytes` | 문자열 또는 바이트 | 바이트 |
| 9 `BoolArray`, 10 `Int32Array`, 11 `Float32Array` | 배열 또는 읽기 전용 Span | 원소 수 |
| 12 `Vector2Array`, 13 `Vector3Array`, 14 `QuaternionArray` | 배열 또는 읽기 전용 Span | 원소 수 |
| 15 `UTF8StringArray` | `string[]` | 2 + 각 문자열의 (2 + UTF-8 바이트 수)의 합 |

표준 패킷에서 용량은 최댓값입니다. `FieldCapacity(i)`의 반환 단위는 숫자 배열도 **바이트**입니다. 최악의 경우에 65,535 B를 넘는 스키마는 생성할 수 없습니다. 이때는 스트림을 만들기 전에 필드를 여러 스키마로 나누세요.

예를 들어 `new ANDCField("levels", FieldType.Float32Array, 64)`의 원소 수는 최대 64개이고 `schema.FieldCapacity(i)`는 256입니다. 문자열 배열 `["A", "한"]`에는 개수 2바이트, 길이 두 개 4바이트, UTF-8 본문 4바이트로 총 10바이트가 필요합니다.

## 필드별 정책 {#pick-a-policy-for-each-field}

- **Lossless**는 부동소수점 비트 패턴까지 원본 그대로 보존합니다. 기본값이며 불리언, 정수, 문자열, 바이트에는 이 정책만 사용할 수 있습니다.
- **ErrorBounded**는 실제 복원값의 오차를 양수인 `tolerance`와 비교합니다. 회전 이외의 값은 `minimum`과 `maximum`을 정합니다. 기본 범위는 0~1입니다. 표준 패킷에서는 양자화에 실패하면 정확한 표현을 쓸 수 있지만, 바이트 제한을 초과하면 패킷 생성에 실패할 수 있습니다.
- **FixedBudget**은 성분당 `bits`비트로 시작합니다. 기본값은 12이고 범위는 2~24입니다. 표준 패킷이 예산을 초과하면 이 정책을 쓰는 필드들의 공통 정밀도 상한을 낮출 수 있습니다. 패킷 크기나 오차 상한을 보장하지는 않습니다.

## 오차 단위 정하기 {#specify-the-error-in-the-right-units}

`using K13A.ANDC;`를 추가하고 메서드 안에서 다음과 같이 정의합니다.

```csharp
var position = new ANDCField("position", FieldType.Vector3)
{
    policy = CompressionPolicy.ErrorBounded,
    minimum = -16f,
    maximum = 16f,
    metric = ErrorMetric.Euclidean,
    tolerance = 0.001f
};
var schema = new ANDCSchema(DecoderTarget.Gpu, position);
```

좌표 단위가 미터라면 위 설정은 위치 오차의 **거리**를 1 mm로 제한합니다. 기본값인 `Component`로 축마다 1 mm를 허용하면 실제 거리 오차는 약 1.73 mm까지 커질 수 있습니다.

| 기준 | 복원값 검사 방법 |
| --- | --- |
| `Component` | 각 성분의 절대 오차가 허용치 이하 |
| `Relative` | 절대 오차가 `max(absoluteFloor, tolerance * abs(input))` 이하 |
| `Euclidean` | 벡터마다 차이의 길이를 검사하며 `Float32Array`는 배열 전체를 하나의 벡터로 검사 |
| Quaternion | q와 −q를 같은 회전으로 보는 최단 회전각, 단위는 도 |

`Relative`와 `Euclidean`은 `Cpu` 또는 `Gpu` 스키마의 `ErrorBounded` 숫자 필드에 사용합니다. 회전에는 지정할 수 없습니다. `Relative`에서 0 근처의 작은 오차도 허용하려면 `absoluteFloor`를 양수로 설정하세요. `Float32Array`의 `Euclidean` 비트 수 계산에는 실제 길이가 짧아도 최대 원소 수의 제곱근을 사용합니다.
