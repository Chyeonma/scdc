#!/bin/sh
set -eu

umask 077
mkdir -p "$Modules__Identity__UserSearch__CursorKeyRingPath" "$Modules__Messaging__FingerprintKeyDirectory"
head -c 32 /dev/urandom > "$Modules__Messaging__FingerprintKeyDirectory/dm-local-v1.key"

# Apply the same owner upgrades as the CI test database.
for migration in \
    identity/20261126_e4-01_email_upgrade.sql \
    identity/20261129_acc-w05_validation.sql \
    identity/20261129_acc-w06_operator.sql \
    identity/20261130_acc-w07_retention.sql \
    community/20261130_com-w09_admission.sql \
    community/20261130_com-w10_invitations.sql
do
    ConnectionStrings__Migration="$ConnectionStrings__TestDatabase" \
        dotnet tools/SCDC.DbMigrator/bin/Release/net10.0/SCDC.DbMigrator.dll "database/postgres/$migration"
done
dotnet test tests/SCDC.Media.Tests -c Release --no-build
python3 scripts/test_backend.py
