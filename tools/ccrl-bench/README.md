# Calibrate the CCRL Blitz time control for an EC2 instance type

CCRL Blitz plays 2'+1" on an Intel i7-4770K. CCRL uses Stockfish 10 `bench` to find the equivalent time control on another machine (see the [CCRL Blitz about page](https://computerchess.org.uk/ccrl/404/about.html)). Stockfish 10 `bench` takes 2054 ms on the reference i7-4770K and searches 3,939,338 nodes. The equivalent time control on a machine is 2'+1" × (local bench ms / 2054), applied to both the base time and the increment.

A gauntlet on an EC2 instance plays `nproc - 1` games at once. `user-data.sh` measures the bench time under that same load, because that is the per-core speed each gauntlet game gets. On c7a.16xlarge the loaded bench was 20% slower than an idle bench. An idle calibration (`83+0.69`) would give each engine about 17% less search per game than the reference machine.

`CcrlBlitz` in `src/Veloce.Runner/Domain/CcrlBlitz.cs` turns the measured milliseconds into the gauntlet's default `--tc`.

## Measure an instance type

The instance needs outbound internet access to download Stockfish 10. Launch it in a default VPC subnet that assigns a public IP. Your vCPU quota must cover the instance type.

1. Launch the instance with the pinned runner AMI. `user-data.sh` runs at boot, and the instance terminates itself after 30 minutes.

	```bash
	ami=$(jq -r .image artifacts/runner/images/aws/us-east-2.json)
	aws ec2 run-instances --region us-east-2 --instance-type c7a.16xlarge --image-id "$ami" \
		--instance-initiated-shutdown-behavior terminate \
		--user-data file://tools/ccrl-bench/user-data.sh \
		--tag-specifications 'ResourceType=instance,Tags=[{Key=Name,Value=ccrl-bench}]'
	```

2. Read the summary from the serial console. The script finishes about two minutes after launch. Repeat the command until the `CCRL end` line appears.

	```bash
	aws ec2 get-console-output --region us-east-2 --instance-id i-0123456789abcdef0 --latest --output text | grep '^CCRL'
	```

3. Terminate the instance.

	```bash
	aws ec2 terminate-instances --region us-east-2 --instance-ids i-0123456789abcdef0
	```

Every run must report `nodes=3939338`. Any other count means the binary or the bench differs from CCRL's reference.

## Record the result

1. Set `loadedStockfish10BenchMilliseconds` on the instance type's entry in `src/Veloce.Runner/Providers/Aws/AwsTypes.cs` to the `median` from the `CCRL loaded` line.
2. Add a row for the instance type to `GauntletDefaultsToTheCcrlBlitzTimeControlOfACalibratedMachine` in `src/Veloce.Runner.UnitTests/Commands/CommandBindingTests.cs`. If the instance type has a row in `GauntletWithoutTcRejectsUncalibratedTargets`, delete that row.

## Results

| Instance type | Zone | CPU | Loaded median | Loaded p10, p90 | Loaded runs | Idle median | Time control |
| --- | --- | --- | --- | --- | --- | --- | --- |
| c7a.16xlarge | us-east-2a | AMD EPYC 9R14 | 1714 ms | 1693 ms, 1740 ms | 630 | 1423 ms | `100+0.83` |
| c7a.16xlarge | us-east-2c | AMD EPYC 9R14 | 1726 ms | 1708 ms, 1746 ms | 630 | 1424 ms | `101+0.84` |

The c7a.16xlarge runs all searched 3,939,338 nodes. `AwsTypes.cs` uses the first run. The two instances differ by 0.7%, which moves the time control by less than one second.
