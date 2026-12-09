# Running on AWS EC2

The runner can stream an SPRT, match or gauntlet from an on-demand EC2 instance in `us-east-2`. Run AWS commands only with the intended AWS profile.

## Setup

1. Install AWS CLI v2, Docker with Buildx, and OpenSSH. Sign in to AWS, for example with `aws sso login`. Set `AWS_PROFILE` if you use a named profile.
2. In `us-east-2`, use an account with a default VPC and a public default subnet in an Availability Zone that offers the instance type. The AWS identity needs EC2 launch, tag, describe, stop, image creation, and cleanup permissions. It also needs `ssm:GetParameter` for the Canonical Ubuntu base image, Scheduler list, create, read, and delete permissions, and IAM permissions to manage and pass the `veloce-runner-watchdog` role to Scheduler.
3. Run `just aws-build-image` once per checkout to bake and pin the runner AMI. Rebuild when the worker, the opening book catalog in `src/Veloce.Runner/Domain/OpeningBooks.cs`, or packaged engine releases change. The bake downloads and verifies every pinned book, and a run fails before leasing if the pinned AMI lacks its book. If you already have a compatible runner AMI in `us-east-2`, pass `--ami <id>` to the run instead.

## Running

Use `just sprt-aws`, `just sprt-dirty-aws`, `just sprt-nonreg-aws` or `just sprt-dirty-nonreg-aws` for an SPRT, `just match-aws` for a fixed-length match, and `just gauntlet-aws` for a gauntlet (see `docs/gauntlet.md`).

Run `dotnet run --project src/Veloce.Runner -- sprt --help` for the default instance type. The Standard vCPU quota must fit the default match host and the `t3.medium` builder if you want to run both at once. Once you have HPC vCPU quota, use `--instance-type hpc6a.48xlarge`. To make it the default without rebuilding the AMI, change `Ec2InstanceType.DefaultName` in `src/Veloce.Runner/Domain/AwsTypes.cs`. Calibrate `hpc6a.48xlarge` with `tools/ccrl-bench/README.md` first, or gauntlets without `--tc` fail.

AWS recipes accept runner options such as `--max-seconds`, and the AWS SPRT recipes also accept `--no-reuse`. Leases default to 14,400 seconds and accept 300 to 43,200. The runner allows SSH from your discovered public IPv4 address only. If your SSH egress differs, pass `--ssh-cidr <network>` to the run or to `just aws-build-image`.

## Cleanup

Instances terminate when their lease ends even if the runner dies, and the runner sweeps expired resources before each launch.

- `just aws-status` lists instances, watchdogs, and leftovers.
- `just aws-cleanup --dry-run` previews cleanup.
- `just aws-cleanup` removes expired resources.
- `just aws-cleanup --instance <id>` terminates one runner instance.
- `just aws-cleanup --all` also terminates active runner instances in the account.

Cleanup does not deregister AMIs or delete their snapshots.
