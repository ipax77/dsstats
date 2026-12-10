#!/usr/bin/env bash
set -Eeuo pipefail

setup=${DSS_SETUP_ROOT:-/opt/dsstats-server}
source "$setup/deploy/lib.sh"
repo=mcr.microsoft.com/dotnet/aspnet
if [[ $# == 0 ]]; then
    result=$(docker pull "$repo:10.0")
    digest=$(sed -n 's/^Digest: //p' <<<"$result")
    [[ $digest =~ ^sha256:[0-9a-f]{64}$ ]] || die "Could not resolve runtime digest."
    docker run --rm --network none "$repo@$digest" dotnet --list-runtimes
    printf 'To apply this image, run: %s %s\n' "$0" "$digest"
    exit 0
fi
[[ $# == 1 && $1 =~ ^sha256:[0-9a-f]{64}$ ]] || die "Expected one sha256 image digest."
candidate="$repo@$1"
apps="$setup/docker/apps"
env_file="$apps/.env"
[[ ! -f $setup/deploy/deploy.env ]] || load_env_file "$setup/deploy/deploy.env"
load_env_file "$env_file"
exec 9>"${DSS_STATE_ROOT:?}/deploy-server.lock"
flock -n 9 || die "Another deployment is running."
load_env_file "$env_file"
old=$DOTNET_ASPNET_IMAGE
[[ $old == "$repo@sha256:"* ]] || die "Current runtime must be digest-pinned."
[[ $(grep -c '^DOTNET_ASPNET_IMAGE=' "$env_file") == 1 ]] || die "Expected one runtime pin."
compose=(docker compose --env-file "$env_file" -f "$apps/compose.yaml")
api=http://127.0.0.1:${DSS_API_HOST_PORT:-6976}
web=http://127.0.0.1:${DSS_WEB_HOST_PORT:-6876}
check_service() {
    if [[ $1 == api ]]; then
        wait_for_url "${DSS_API_LIVE_URL:-$api/health/live}" &&
            wait_for_url "${DSS_API_DB_SMOKE_URL:-$api/api10/Stats}"
    else
        wait_for_url "${DSS_WEB_LIVE_URL:-$web/health/live}" && wait_for_url "$web/"
    fi
}
for service in api web; do
    id=$("${compose[@]}" ps -q "$service")
    [[ $(docker inspect --format '{{.Config.Image}}' "$id") == "$old" ]] ||
        die "$service differs from the configured runtime."
    check_service "$service" || die "$service failed its pre-update checks."
done
[[ $candidate != "$old" ]] || { echo "Both services already use $candidate"; exit 0; }
docker pull "$candidate"
runtimes=$(docker run --rm --network none "$candidate" dotnet --list-runtimes)
grep -q '^Microsoft.AspNetCore.App 10\.0\.' <<<"$runtimes" || die "Expected ASP.NET 10.0."
export DOTNET_ASPNET_IMAGE="$candidate"
"${compose[@]}" config --quiet
pending=$(mktemp "$apps/.runtime-env.XXXXXX")
changed=()
finish() {
    local status=$?
    trap - EXIT INT TERM
    if (( status != 0 )); then
        export DOTNET_ASPNET_IMAGE="$old"
        for service in "${changed[@]}"; do
            "${compose[@]}" up -d --no-deps --wait "$service" && check_service "$service" ||
                echo "Rollback needs attention for $service" >&2
        done
    fi
    rm -f -- "$pending"
    exit "$status"
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
cp --preserve=mode,ownership "$env_file" "$pending"
sed "s|^DOTNET_ASPNET_IMAGE=.*|DOTNET_ASPNET_IMAGE=$candidate|" "$env_file" >"$pending"
for service in api web; do
    changed+=("$service")
    "${compose[@]}" up -d --no-deps --wait --wait-timeout 120 "$service"
    check_service "$service"
done
mv -fT "$pending" "$env_file"
changed=()
printf '%s\t%s\t%s\n' "$(date -u +%FT%TZ)" "$old" "$candidate" >>"$DSS_STATE_ROOT/runtime-updates.tsv"
echo "API and web passed smoke checks on $candidate"
