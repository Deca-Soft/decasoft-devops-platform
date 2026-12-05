#!/usr/bin/env bash
# Runs the reading phases of the app settings test and keeps a log with statuses only (no values).
cd "$(dirname "$0")"
{
  echo "### started $(date -u '+%Y-%m-%d %H:%M UTC')"
  echo "### 03 probe";  bash ./03-probe.sh
  echo "### 04 deploy"; bash ./04-deploy.sh
  echo "### 05 detect"; bash ./05-detect.sh
  echo "### finished $(date -u '+%Y-%m-%d %H:%M UTC')"
} 2>&1 | tee results.log
