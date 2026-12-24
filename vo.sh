#!/bin/sh
# the already built vo, for quick calls
export MSYS_NO_PATHCONV=1
exec ${DOTNET:-dotnet} "$(dirname "$0")/src/Vo/bin/Release/net10.0/vo.dll" "$@"
