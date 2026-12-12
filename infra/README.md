# AWS evidence path — deployment and verification

This path is optional for local development and required only when you want to
run the cloud evidence pipeline:

1. **S3 evidence lake** — uploads annotated evidence images,
   `evaluation.json` and `agent-summary.json` to a versioned bucket with
   server-side encryption.
2. **Lambda aggregation** — `vpv-defect-aggregator` receives the batch summary,
   counts pass/reject/quarantine/escalate outcomes, and writes CloudWatch
   metrics.
3. **SNS review alerts** — notifies the quality owner when a run contains
   quarantine or escalation cases.

The edge side does the inspection: the WPF app and competition CLI run
OpenCV 5 detection and the action policy locally. AWS only stores evidence,
aggregates results, and sends notifications.

## 1. Prerequisites

- AWS CLI v2, configured with `aws configure` or SSO; verify with
  `aws sts get-caller-identity`.
- Permissions for S3, SNS, Lambda, IAM roles and CloudWatch metrics.
- The examples below use `ap-northeast-1`; change the region if needed.

## 2. Deploy the stack

```powershell
aws cloudformation deploy `
  --template-file infra/template.yaml `
  --stack-name vpv-inspection `
  --capabilities CAPABILITY_NAMED_IAM `
  --parameter-overrides AlertEmail=quality@example.com
```

`AlertEmail` is optional. If omitted, no email subscription is created.

Read the stack outputs:

```powershell
aws cloudformation describe-stacks `
  --stack-name vpv-inspection `
  --query "Stacks[0].Outputs" --output table
```

Use the resulting `BucketName`, `TopicArn` and `FunctionName`.

> **SNS double opt-in:** the first deployment sends an
> "AWS Notification - Subscription Confirmation" email to the alert address.
> SNS will not deliver notifications until the subscription is confirmed.

## 3. Configure the edge process

```powershell
$env:AWS_REGION           = "ap-northeast-1"
$env:VPV_S3_BUCKET        = "<BucketName output>"
$env:VPV_LAMBDA_FUNCTION  = "<FunctionName output>"
$env:VPV_SNS_TOPIC        = "<TopicArn output>"
```

Credentials use the AWS SDK default chain (environment variables, `~/.aws`,
SSO, or an instance role). No keys are written into this repository.

## 4. End-to-end verification

```powershell
# 1) Full local pipeline: dataset -> evaluation -> agent loop -> dry-run AWS
dotnet run --project VirtualPathVision.Competition -- all

# 2) Real upload + Lambda invoke + optional SNS
dotnet run --project VirtualPathVision.Competition -- aws
```

Acceptance checks (all required):

```powershell
# Bucket contains objects under the runId prefix
aws s3 ls "s3://$env:VPV_S3_BUCKET/detections/" --recursive | Select-Object -Last 10

# Lambda returns an aggregation result (also printed by the competition console)
aws lambda invoke `
  --function-name $env:VPV_LAMBDA_FUNCTION `
  --payload '{"runId":"smoke","agent":{"byAction":{"Pass":10,"Reject":2}}}' `
  out.json ; Get-Content out.json

# CloudWatch metrics were published
aws cloudwatch list-metrics --namespace "VPV/Inspection"

# Optional: send one manual notification
aws sns publish --topic-arn $env:VPV_SNS_TOPIC `
  --subject "VPV smoke test" --message "pipeline ok"
```

`artifacts/aws-receipt.json` records `mode`, the uploaded object list, the
Lambda response and `snsMessageId` after a live run. That receipt is the
machine-readable evidence to attach to a submission.

## 5. Without credentials

If `VPV_S3_BUCKET` is not configured, or `--dry-run` is passed, the `aws`
command makes no network calls. It prints the plan and writes a receipt with
`mode: dry-run`, so the full local pipeline can be reproduced without an AWS
account. Do not describe this receipt as a live deployment.

## 6. Cleanup

```powershell
# Remove the bucket version history and the stack
aws s3 rm "s3://$env:VPV_S3_BUCKET" --recursive
aws cloudformation delete-stack --stack-name vpv-inspection
```

The template's lifecycle policy expires evidence objects after 90 days, and
non-current versions after 30 days.
