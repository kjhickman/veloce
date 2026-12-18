# Running on a remote machine

The runner can run an SPRT, match, gauntlet, SPSA tune, speed comparison or profile on a leased remote machine. A provider leases the machine, and the runner image hosts the run. The current provider is AWS EC2. Its setup and limits are in [Current provider: AWS EC2](#current-provider-aws-ec2).

## Running

Run `just remote build-image` once per checkout to bake and pin the runner image. Then add `--remote` to `just sprt`, `just match`, `just gauntlet`, `just spsa`, `just bench-speed`, `just bench-speed-threads <threads> <runs>` or `just profile` (see `docs/sprt.md`, `docs/gauntlet.md`, `docs/spsa.md`, `docs/bench.md` and `docs/multi-threaded.md`).

A remote run accepts these options:

- `--machine <type>` selects the machine type. The provider sets the default.
- `--image <id>` runs a compatible runner image instead of the pinned image.
- `--max-seconds <seconds>` sets the lease lifetime. The provider sets the default and the limits.
- `--ssh-cidr <network>` sets the IPv4 network that can SSH to the machine. By default, the runner allows only your discovered public IPv4 address. If your SSH egress differs, pass `--ssh-cidr` to the run or to `just remote build-image`.

A run that passes one of these options without `--remote` fails. `--no-reuse` is not a remote option: every SPRT accepts it, remote or local.

## Runner image

Rebuild the image with `just remote build-image` when the worker, the opening book catalog in `src/Veloce.Runner/Domain/OpeningBooks.cs`, or the packaged engine releases change. The bake downloads and verifies every pinned book, and a match run fails before leasing if the pinned image lacks its book. Remote `bench-speed`, `profile` and `spsa` upload self-contained engine binaries over SSH and do not run the worker, so they do not require rebuilding the image. A remote `spsa` run also fails before leasing if the pinned image lacks its book.

## Cleanup

Machines terminate when their lease ends even if the runner dies, and the runner sweeps expired resources before each launch.

- `just remote status` lists machines, watchdogs, and leftovers.
- `just remote cleanup --dry-run` previews cleanup.
- `just remote cleanup` removes expired resources.
- `just remote cleanup --instance <id>` terminates one runner machine.
- `just remote cleanup --all` also terminates active runner machines in the account.

Cleanup does not delete runner images.

## Current provider: AWS EC2

A remote machine is an on-demand EC2 instance in `us-east-2`, and the runner image is an AMI. The provider code is in `src/Veloce.Runner/Providers/Aws/`. Run remote commands only with the intended AWS profile.

### Setup

1. Install AWS CLI v2, Docker with Buildx, and OpenSSH. Sign in to AWS, for example with `aws sso login`. Set `AWS_PROFILE` if you use a named profile.
2. In `us-east-2`, use an account with a default VPC and a public default subnet in an Availability Zone that offers the instance type. The AWS identity needs EC2 launch, tag, describe, stop, image creation, and cleanup permissions. It also needs `ssm:GetParameter` for the Canonical Ubuntu base image, Scheduler list, create, read, and delete permissions, and IAM permissions to manage and pass the `veloce-runner-watchdog` role to Scheduler.
3. Run `just remote build-image`. It pins the AMI in `artifacts/runner/images/aws/us-east-2.json`. If you already have a compatible runner AMI in `us-east-2`, pass `--image <id>` to the run instead.

### Machine types

`--machine` accepts an EC2 instance type:

- `c7a.16xlarge` is the default. It has 64 cores and a CCRL Blitz calibration.
- `hpc6a.48xlarge` has 96 cores and no calibration. Calibrate it with `tools/ccrl-bench/README.md` first, or gauntlets without `--tc` fail.

The Standard vCPU quota must fit the default match host and the `t3.medium` builder if you want to run both at once. `hpc6a.48xlarge` needs HPC vCPU quota. To make it the default without rebuilding the AMI, change `Ec2InstanceType.DefaultName` in `src/Veloce.Runner/Providers/Aws/AwsTypes.cs`.

### Lease lifetime

Match leases (`sprt`, `match`, `gauntlet`) default to 14,400 seconds, SPSA leases (`spsa`) default to 18,000 seconds, speed leases (`bench-speed`, `profile`) default to 1,800 seconds, and `--max-seconds` accepts 300 to 43,200.

### Cleanup

`just remote cleanup` does not deregister AMIs or delete their snapshots.
