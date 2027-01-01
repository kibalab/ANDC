# 측정과 진단

## 성공과 실패를 함께 측정하기 {#measure-accepted-and-rejected-updates}

[첫 예제](quickstart.md)의 스키마를 사용합니다. 아래 `capture`는 같은 스키마로 만든 `ANDCFrame`에 입력값을 채워 순서대로 제공하는 컬렉션입니다. 실시간이라면 캡처 전에 분석기를 한 번 만들고 원본 프레임을 재사용하기 전에 `Measure`를 호출합니다.

```csharp
var stats = new ANDCAnalyzer(schema);
foreach (var frame in capture)
    stats.Measure(frame, budget: 160);

Debug.Log($"Accepted {stats.Frames}, rejected {stats.Rejected}");
if (stats.Frames > 0)
{
    Debug.Log($"{stats.MeanPacketBytes:F2} B mean, {stats.MaxPacketBytes} B peak");
    Debug.Log($"Savings {stats.Savings:P2}, encode {stats.EncodeMicroseconds:F2} us");
    Debug.Log($"Field 1: peak {stats[1].PeakError}, violations {stats[1].Violations}");
}
```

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

예를 들어 원본 260 B를 93 B로 보내면 64.23%를 절약합니다. 압축 배율은 2.80:1입니다. 33 B 상수 패킷만 예산에 들어간다면 평균 크기는 더 작아지지만 정작 움직이는 신호를 잃습니다.

## 예상과 다를 때 {#diagnose-unexpected-results}

| 증상 | 먼저 확인할 내용 |
| --- | --- |
| 값 설정 실패 | 타입, 인덱스, 원소 수, UTF-8 바이트 용량을 확인하고 이전 값을 명시적으로 지웁니다. |
| 인코딩 실패 | 같은 로컬 스키마 인스턴스인지, 오프셋 뒤의 공간과 예산이 충분한지, Compact 필드가 모두 채워졌는지 확인합니다. |
| 디코딩 실패 | 지문, 패딩을 뺀 실제 길이, CRC, 양쪽의 레이아웃을 비교합니다. |
| 모델 블록이 없음 | 타깃, 모델 차원, 배열 길이, 보정 비용을 확인합니다. 상수 블록은 모델을 거치지 않습니다. |
| 셰이더 결과가 0 | 조회 실패와 실제 0을 구분합니다. 텍스처 포맷, 필드 인덱스, 스키마와 CRC 검사를 확인합니다. |
| 각도 오차는 작은데 손 위치가 다름 | 계층 구조, 로컬 축, 부모 회전을 비교하고 말단 위치의 거리를 따로 측정합니다. |
