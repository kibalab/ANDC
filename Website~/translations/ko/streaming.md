# 스트리밍 API

예제는 [첫 패킷](quickstart.md)의 두 필드를 그대로 사용합니다. 스키마, 스트림, 프레임, 패킷 버퍼는 **초기화할 때 한 번만** 만듭니다. 스트림은 작업용 메모리를 재사용하므로 동시에 실행하는 작업마다 스트림과 프레임을 따로 둡니다.

## 실시간 스트림의 전송량 계산하기 {#stream-budget}

초당 60회, 매번 93 B를 보내면 전송 계층의 오버헤드를 제외하고 5,580 B/s(44.64 kbit/s)가 필요합니다. 고정 전송률을 뜻하지는 않습니다. 실제 스트림에서는 전송한 패킷 길이의 합을 경과 시간으로 나누고 값 설정 실패와 [인코딩 거부](measurement.md)를 따로 집계하세요. 순간적으로 큰 패킷이 문제가 된다면 패킷당 바이트 한도를 둡니다.

## 버퍼 중간부터 기록하기 {#write-at-an-offset}

```csharp
using K13A.ANDC;

public sealed class ChannelWriter
{
    readonly ANDCFrame frame;
    readonly ANDCStream encoder;

    public ChannelWriter(ANDCSchema schema)
    {
        frame = new ANDCFrame(schema);
        encoder = new ANDCStream(schema);
    }

    public bool Write(int sequence, float[] levels, byte[] buffer,
                      int offset, int budget, out int length)
    {
        length = 0;
        frame.Clear();
        return frame.TrySet(0, sequence)
            && (levels == null || frame.TrySetArray(1, levels))
            && encoder.TryEncode(frame, buffer, offset, budget, out length);
    }
}
```

이 예제는 `null`을 필드 생략으로, 빈 배열을 원소가 0개인 값으로 구분합니다. 먼저 `Clear()`를 호출하므로 이번에 생략한 값이 이전 프레임에서 넘어오지 않습니다. 값 설정에 실패해도 이전 값이 지워지지 않으므로 반환값을 반드시 확인하세요.

`budget`은 `offset` **위치부터** 사용할 수 있는 바이트 수입니다. 애플리케이션 헤더가 8 B라면 오프셋은 8, 예산은 최대 `buffer.Length - 8`입니다. 반환된 길이에 이 헤더는 포함되지 않습니다. 가장 큰 패킷까지 허용하려면 `schema.MaxPacketSize`에 헤더 크기를 더해 할당합니다. `MinPacketSize`는 가능한 길이의 하한일 뿐 권장 버퍼 크기가 아닙니다.

| 결과 | 처리 |
| --- | --- |
| `true` | `offset`부터 `length`바이트만 전송합니다. 비동기 전송이 끝나기 전에 버퍼를 덮어쓰지 마세요. |
| `false` | 길이는 0이고 패킷 버퍼는 그대로입니다. 기존 내용을 전송 큐에 넣지 말고 스키마 인스턴스, 용량, 예산을 점검합니다. |

## 패킷이 유효할 때만 반영하기 {#receive-atomically}

스트림과 프레임에는 **같은 로컬 스키마 인스턴스**를 넘깁니다. 다른 프로세스에서는 동일한 정의로 별도 인스턴스를 만듭니다. 아래 예제는 순서대로 도착한 패킷을 읽고 마지막으로 받은 레벨을 복사해 보관합니다.

```csharp
using System;
using K13A.ANDC;

public sealed class ChannelReader
{
    readonly ANDCStream decoder;
    readonly ANDCFrame received;
    readonly float[] levels;
    int count;

    public int Sequence { get; private set; }
    public bool HasLevels { get; private set; }
    public ReadOnlySpan<float> Levels => levels.AsSpan(0, count);

    public ChannelReader(ANDCSchema schema)
    {
        decoder = new ANDCStream(schema);
        received = new ANDCFrame(schema);
        levels = new float[schema.FieldCapacity(1) / sizeof(float)];
    }

    public bool Read(byte[] buffer, int offset, int length)
    {
        if (!decoder.TryDecode(buffer, offset, length, received) ||
            !received.TryGet(0, out int id))
            return false;

        Sequence = id;
        HasLevels = received.TryGetArray<float>(1, out var current);
        if (HasLevels)
        {
            current.CopyTo(levels);
            count = current.Length;
        }
        return true;
    }
}
```

위 클래스를 각각 `ChannelWriter.cs`와 `ChannelReader.cs`에 넣습니다. `schema`가 선언된 [`ChannelLoopback.Start`](quickstart.md#run-a-round-trip) 끝에 다음 테스트를 추가하세요.

```csharp
var writer = new ChannelWriter(schema);
var reader = new ChannelReader(schema);
var buffer = new byte[8 + schema.MaxPacketSize];
var updates = new float[][] { new[] { 0.5f }, null, System.Array.Empty<float>() };
for (int i = 0; i < updates.Length; i++)
{
    if (!writer.Write(i + 1, updates[i], buffer, 8, 100, out int length) ||
        !reader.Read(buffer, 8, length))
    {
        Debug.LogError($"Update {i + 1} failed");
        return;
    }
    Debug.Log($"{reader.Sequence}: {reader.HasLevels}, {reader.Levels.Length}");
}
```

출력은 `1: True, 1` → `2: False, 1` → `3: True, 0`입니다. 필드를 생략하면 리더가 복사해 둔 값이 남고, 빈 배열을 보내면 지워집니다. 읽기에 실패하면 공개 상태는 바뀌지 않습니다. `TrySetArray` 자체는 null을 거부합니다. null을 생략으로 해석하는 것은 `ChannelWriter`입니다.

디코더는 작업용 메모리에서 패킷을 검사하고 성공한 경우에만 `received`와 저장소를 교환합니다. 실패하면 마지막 성공 프레임이 유지됩니다. 성공하면 필드 존재 여부까지 **통째로 교체**합니다. 생략된 필드의 이전 값을 유지하려면 애플리케이션이 따로 보관하세요.

자동으로 붙는 일련번호나 타임스탬프는 없습니다. 순서가 중요하다면 복원한 일련번호를 마지막으로 적용한 번호와 비교한 뒤 상태를 갱신합니다. 연속 바이트 스트림에서는 패킷 경계를 구분해야 합니다. 특히 Compact에는 길이 필드가 없습니다.

## 값에 접근하기 {#access-values-without-copying-them-out}

| 값 | 기록 | 읽기 |
| --- | --- | --- |
| 고정값 | `TrySet(i, value)` | `TryGet(i, out T value)` |
| 타입 배열 | `TrySetArray(i, values)` | `TryGetArray<T>(i, out var view)` |
| 바이트 | `TrySetBytes(i, bytes)` | `Bytes(i)` |
| 문자열 | `TrySetString`, `TrySetStrings` | `GetString`, `GetStrings` |
| 필드 존재 여부 | `Remove(i)` 또는 `Clear()` | `Has(i)` |

`schema.IndexOf(key)`는 한 번만 조회하고 결과가 −1이면 인덱스로 접근하지 마세요. 배열을 기록하면 프레임 내부로 복사합니다. 읽을 때 돌려받는 Span은 내부 저장소를 가리키므로 다음 디코딩이나 값 변경 전에 사용하세요. 지연 콜백에 넘기려면 복사합니다. 문자열 생성 비용을 피하려면 `Bytes`로 UTF-8을 직접 읽습니다. 문자열 배열 내부의 null 원소는 빈 문자열로 복원됩니다.

`Color`는 원소 4개의 `Float32Array`에 `TrySetColor`와 `TryGetColor`로 기록하고 읽습니다. RGBA 순서이며 색 공간을 변환하지 않습니다. `Matrix4x4`는 용량 16의 배열에 `TrySetMatrix`와 `TryGetMatrix`로 열 우선 저장합니다. 무손실 필드에 `tryTrs: true`를 지정하면 송신측에서 재합성한 행렬이 비트 단위로 일치할 때만 10개 값으로 줄입니다. 항상 16개 성분을 읽는다면 끄세요.
