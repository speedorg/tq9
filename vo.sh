#!/bin/sh
# the already built vo, for quick calls
export MSYS_NO_PATHCONV=1
R=$(cd "$(dirname "$0")" && pwd); command -v cygpath > /dev/null && R=$(cygpath -m "$R")
exec "${DOTNET:-dotnet}" "$R/src/Vo/bin/Release/net10.0/vo.dll" "$@"
