#!/usr/bin/env bash
# 実機の試験の後片付け。up.sh が作ったコンテナとネットワークだけを削除する。
set -uo pipefail
docker rm -f corldap-ldap >/dev/null 2>&1
docker network rm corldap-net >/dev/null 2>&1
exit 0
