# 측정과 진단

## 성공과 실패를 함께 측정하기 {#measure-accepted-and-rejected-updates}

[`ChannelLoopback.Start`](quickstart.md#run-a-round-trip)에서 `levels`를 처음의 등간격 값으로 되돌리고 메서드 끝에 아래 코드를 넣습니다. 세 입력에 같은 `schema`와 160 B 한도를 씁니다.

```csharp
var outlier = (float[])levels.Clone();
outlier[0] = 1.5f;
var stats = new ANDCAnalyzer(schema);
foreach (var sample in new[] { new float[64], levels, outlier })
{
    if (!source.TrySet(0, 42) || !source.TrySetArray(1, sample))
        throw new System.InvalidOperationException("Bad sample");
    stats.Measure(source, budget: 160);
}

Debug.Log($"Accepted {stats.Frames}, rejected {stats.Rejected}");
if (stats.Frames > 0)
{
    Debug.Log($"{stats.MeanPacketBytes:F2} B mean, {stats.MaxPacketBytes} B peak");
    Debug.Log($"Savings {stats.Savings:P2}, encode {stats.EncodeMicroseconds:F2} us");
    Debug.Log($"Field 1: peak {stats[1].PeakError}, violations {stats[1].Violations}");
}
```

출력은 `Accepted 2, rejected 1`입니다. 33 B와 93 B의 평균은 63 B입니다. 285 B 패킷은 한도를 넘겨 평균에서 빠집니다.

`Measure`는 압축과 복원을 추가로 실행합니다. 인코딩에 실패하면 false를 반환하고 `Rejected`를 증가시킵니다. 전송 시간, 다음 프레임을 기다린 시간, 셰이더 실행 시간은 측정하지 않습니다. 로그는 측정 후에 출력합니다. 내장 분석기는 새 기본 스트림을 사용합니다. `PoseSearch`별 차이를 비교하려면 각 설정으로 스트림을 직접 실행해 길이와 실패 횟수를 집계하세요.

| 지표 | 해석 |
| --- | --- |
| `Frames`, `Rejected` | 인코딩 성공과 실패 횟수입니다. 거부율은 실패 수 / 전체 시도 수입니다. |
| `Savings` | 성공한 프레임에서 1 − 전체 패킷 바이트 / 존재하는 원본 값의 전체 바이트입니다. 음수면 더 커진 것입니다. |
| `MinSavings`, `MaxSavings` | 원본이 비어 있는 경우를 뺀 프레임별 절감률의 최솟값과 최댓값입니다. |
| `MinPacketBytes`, `MeanPacketBytes`, `MaxPacketBytes` | 헤더와 CRC를 포함하며 공유 모델, 스키마, 전송 계층은 제외합니다. |
| `stats[i].Blocks(BlockMode.Neural)` | 모델 표현을 사용한 횟수입니다. 다른 설정보다 효율적이었다는 뜻은 아닙니다. |
| `PeakError`, `MeanError`, `Violations` | 해당 필드의 지표로 계산한 오차입니다. 위반 수는 값 불일치나 오차 한도 초과이며 전송 중 유실 횟수가 아닙니다. |

## 같은 조건으로 비교하기 {#compare-two-encoders-fairly}

학습에 쓰지 않은 입력을 같은 허용 오차와 바이트 제한으로 재생합니다. 디코더 타깃을 고정하고 모델이 없는 경우부터 측정한 뒤 모델을 넣어 반복합니다. 각 설정에는 새 스키마와 프레임이 필요합니다. 크기가 큰 프레임이 거부되면서 평균만 낮아질 수 있으므로 거부 횟수도 보고하세요.

위 예제의 `Savings`는 `1 − (33 + 93) / (2 × 260) = 75.77%`입니다. 새 분석기로 한도를 300 B로 올려 다시 실행하면 세 패킷이 모두 통과합니다. 이때 절감률은 `1 − 411 / 780 = 47.31%`로 낮아지지만 누락된 입력은 없습니다.

## 예상과 다를 때 {#diagnose-unexpected-results}

`Violations`가 0인데 `Rejected`가 늘면 `schema.MaxPacketSize`로 다시 실행합니다. 거부된 입력은 오차가 0인 게 아니라 측정 대상에서 빠진 것입니다.

[증상별 문제 해결](troubleshooting.md) · [기록된 측정 결과](benchmarks.md)
