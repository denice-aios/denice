# Sourced by the eng/*.sh scripts that also run under Git Bash on Windows (eng/test-build-slots.sh,
# eng/test-located-types.sh, eng/run-diagnostics.sh, eng/check-release-runtime.sh).
#   windows                 true under Git Bash (MINGW/MSYS) or Cygwin on Windows, false elsewhere.
#   native <path> [<form>]  the path as a native Windows program (dotnet, the loader) reads it: on Windows converted by
#                           cygpath in <form>, -w (backslashes, the default) or -m (forward slashes); elsewhere unchanged.
case "$(uname -s)" in MINGW* | MSYS* | CYGWIN*) windows=true ;; *) windows=false ;; esac
native() { if $windows; then cygpath "${2:--w}" "$1"; else printf '%s\n' "$1"; fi; }
