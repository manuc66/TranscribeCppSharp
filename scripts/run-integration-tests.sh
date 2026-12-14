#!/bin/bash
set -e

# Script to run integration tests with a real model
# Downloads a tiny GGUF model and runs all tests

echo "=== TranscribeCppSharp Integration Tests ==="
echo ""

# Configuration
MODEL_DIR="./test-models"
MODEL_FILE="$MODEL_DIR/ggml-tiny.bin"
MODEL_URL="https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-tiny.bin"

AUDIO_DIR="./test-audio"
AUDIO_FILE="$AUDIO_DIR/jfk.wav"
AUDIO_URL="https://github.com/ggerganov/whisper.cpp/raw/master/samples/jfk.wav"

# Opt-in heavy asset for the diarization tests (MOSS Q4_K_M, ~617 MB).
# Only fetched when WITH_DIARIZATION_MODEL=1; the diarization test skips
# otherwise. Note: this is a floating HF "main" asset (no pinned revision or
# checksum) — the test only requires a recent Q4_K_M that reports
# FeatureDiarization.
MOSS_FILE="$MODEL_DIR/moss-transcribe-diarize-q4-k-m.gguf"
MOSS_URL="https://huggingface.co/handy-computer/MOSS-Transcribe-Diarize-gguf/resolve/main/MOSS-Transcribe-Diarize-Q4_K_M.gguf"

# curl: restrict both direct and redirected URLs to HTTPS
CURL_PROTO="=https"

# Detect platform
OS="$(uname -s)"
ARCH="$(uname -m)"

case "$OS" in
  Linux)  RID="linux" ;;
  Darwin) RID="osx" ;;
  MINGW*|MSYS*|CYGWIN*)  RID="win" ;;
  *)      echo "Unsupported OS: $OS"; exit 1 ;;
esac

case "$ARCH" in
  x86_64|amd64)  RID="${RID}-x64" ;;
  aarch64|arm64) RID="${RID}-arm64" ;;
  *)             echo "Unsupported architecture: $ARCH"; exit 1 ;;
esac

NATIVE_DIR="native-packages/${RID}/runtimes/${RID}/native"

# Create directories
mkdir -p "$MODEL_DIR"
mkdir -p "$AUDIO_DIR"

# Download model if not exists
if [[ ! -f "$MODEL_FILE" ]]; then
    echo "Downloading Whisper tiny model..."
    curl -fSL --proto "$CURL_PROTO" --proto-redir "$CURL_PROTO" -o "$MODEL_FILE" "$MODEL_URL"
    echo "Model downloaded to $MODEL_FILE"
else
    echo "Model already exists at $MODEL_FILE"
fi

# Download audio if not exists
if [[ ! -f "$AUDIO_FILE" ]]; then
    echo "Downloading test audio..."
    curl -fSL --proto "$CURL_PROTO" --proto-redir "$CURL_PROTO" -o "$AUDIO_FILE" "$AUDIO_URL"
    echo "Audio downloaded to $AUDIO_FILE"
else
    echo "Audio already exists at $AUDIO_FILE"
fi

# Download diarization model only on explicit opt-in (large asset)
if [[ "${WITH_DIARIZATION_MODEL:-0}" == "1" ]]; then
    if [[ ! -f "$MOSS_FILE" ]]; then
        echo "Downloading MOSS diarization model (~617 MB)..."
        curl -fSL --proto "$CURL_PROTO" --proto-redir "$CURL_PROTO" -o "$MOSS_FILE" "$MOSS_URL"
        echo "Model downloaded to $MOSS_FILE"
    else
        echo "Diarization model already exists at $MOSS_FILE"
    fi
else
    echo "Skipping diarization model (set WITH_DIARIZATION_MODEL=1 to fetch it)"
fi

# The three role models (VAD, LANGID, DIARIZE) are small enough to fetch
# unconditionally, so the VadSession / LangIdSession / DiarizeSession tests run
# in CI instead of skipping — that is what gives those code paths their
# coverage. Each is pinned to a HuggingFace revision and verified by sha256, so
# a re-upload cannot silently change what the tests run against.
sha256_of() {
    local file="$1"
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum "$file" | awk '{print $1}'
    else
        shasum -a 256 "$file" | awk '{print $1}'
    fi
}

fetch_verified() {
    local url="$1" dest="$2" want="$3" label="$4"
    if [[ -f "$dest" ]] && [[ "$(sha256_of "$dest")" == "$want" ]]; then
        echo "$label already present and verified"
        return
    fi
    echo "Downloading $label..."
    curl -fSL --proto "$CURL_PROTO" --proto-redir "$CURL_PROTO" -o "$dest.tmp" "$url"
    local got
    got="$(sha256_of "$dest.tmp")"
    if [[ "$got" != "$want" ]]; then
        echo "Error: checksum mismatch for $label: expected $want, got $got" >&2
        rm -f "$dest.tmp"
        exit 1
    fi
    mv "$dest.tmp" "$dest"
    echo "$label downloaded to $dest"
}

fetch_verified \
    "https://huggingface.co/handy-computer/silero-vad-v6.2-gguf/resolve/a9b2d61c20ae4ddf3644edb34969e8185a485448/silero-vad-v6.2-F32.gguf" \
    "$MODEL_DIR/silero-vad-v6.2-F32.gguf" \
    "0d871a800c420fdd5d1b17a3aea4296d1c39608f0ff4a9295eb76457eb1c88e6" \
    "Silero VAD v6.2 (~1.2 MB)"

fetch_verified \
    "https://huggingface.co/handy-computer/lang-id-voxlingua107-ecapa-gguf/resolve/e59f0f3847e77723b7d58447ef9456fa0c7e9436/lang-id-voxlingua107-ecapa-Q8_0.gguf" \
    "$MODEL_DIR/lang-id-voxlingua107-ecapa-Q8_0.gguf" \
    "063e6cb0af3d53085fc7d68356dfde5ecee2ffa7bc79855f7e4ff930081bfe3a" \
    "VoxLingua107 ECAPA-TDNN Q8_0 (~27 MB)"

fetch_verified \
    "https://huggingface.co/handy-computer/diar_streaming_sortformer_4spk-v2.1-gguf/resolve/ae4afbb5c3d33b71cf2dbf600022b655ee706dd0/diar_streaming_sortformer_4spk-v2.1-Q8_0.gguf" \
    "$MODEL_DIR/diar_streaming_sortformer_4spk-v2.1-Q8_0.gguf" \
    "a5dacdc650790266c7a362e54e6bf51952015487edaa606c4e11632bc32442a9" \
    "Sortformer diarizer Q8_0 (~139 MB)"

fetch_verified \
    "https://huggingface.co/handy-computer/smart-turn-v3.2-gguf/resolve/c298dfe77553dc2f15a2b2ffee6d256abf96e82a/smart-turn-v3.2-Q8_0.gguf" \
    "$MODEL_DIR/smart-turn-v3.2-Q8_0.gguf" \
    "23ff4cde7f41b2466cfe39ef273ef67d84c00fe203a732b808eafceecdb25982" \
    "Smart Turn v3.2 end-of-turn Q8_0 (~10.6 MB)"

fetch_verified \
    "https://huggingface.co/handy-computer/sava-gguf/resolve/14148ff23a26fb049b8491388b9b23c3ddd05834/sava-Q8_0.gguf" \
    "$MODEL_DIR/sava-Q8_0.gguf" \
    "b44d5ce86b6d45e53284b134b498d3f785c873e36cdc41befe848f00f68620b8" \
    "SAVA end-of-turn + VAD streaming Q8_0 (~28.5 MB)"

# The v0.6 surface has its own adapted models: Cohere Transcribe 2 Nano carries
# TRANSCRIPT_STYLE, and Nemotron-3-Diarization carries the N3DD streaming ext.
fetch_verified \
    "https://huggingface.co/handy-computer/cohere-transcribe-2.0-nano-gguf/resolve/e964315c3683c5c767418452ccce0819f455ac11/cohere-transcribe-2.0-nano-Q4_K_M.gguf" \
    "$MODEL_DIR/cohere-transcribe-2.0-nano-Q4_K_M.gguf" \
    "96685bb54510d43e6cd7c729d02931a232466721cc4de3cec5d5d4f3438bcf81" \
    "Cohere Transcribe 2 Nano Q4_K_M (~335 MB)"

fetch_verified \
    "https://huggingface.co/handy-computer/Nemotron-3-Diarization-gguf/resolve/dfb4385f5adcd8a108821404b787dbf3835b4590/Nemotron-3-Diarization-Q8_0.gguf" \
    "$MODEL_DIR/Nemotron-3-Diarization-Q8_0.gguf" \
    "8bb6dbb3de10c94f2b413e83e0219f6a7c4a86e3a9be3074e2b46e17b9770028" \
    "Nemotron-3-Diarization Q8_0 (~109 MB)"

# The unified Parakeet checkpoint carries v0.6's chunked-attention buffered
# streaming rules (off-menu tuples accepted, chunk >= 1 frame, 120 s window cap).
fetch_verified \
    "https://huggingface.co/handy-computer/nemotron-labs-unified-asr-0.6b-gguf/resolve/b4e9896606dea32ab54d35ad8751e54864fb1af2/nemotron-labs-unified-asr-0.6b-Q4_K_M.gguf" \
    "$MODEL_DIR/nemotron-labs-unified-asr-0.6b-Q4_K_M.gguf" \
    "60135c7fea8cfcce6df60da3edfc2de7cd372238b6dc32f8308d1e1b78eb3e21" \
    "nemotron-labs-unified-asr-0.6b Q4_K_M (~485 MB)"

# Set library path for native library (the CopyNativeLib target also places the
# libs in the app output dir, which the DllImportResolver checks first; these env
# vars are a belt-and-braces fallback and are only meaningful on Unix).
case "$OS" in
  MINGW*|MSYS*|CYGWIN*)
    # Windows: rely on the resolver (output dir / NuGet cache); no LD_LIBRARY_PATH.
    ;;
  Darwin)
    export DYLD_LIBRARY_PATH="$PWD/${NATIVE_DIR}:$DYLD_LIBRARY_PATH"
    ;;
  *)
    export LD_LIBRARY_PATH="$PWD/${NATIVE_DIR}:$LD_LIBRARY_PATH"
    ;;
esac

# Fetch (or refresh after a pin bump) before requiring the library. Running
# FetchNative is a no-op when the ".done" marker matches build/TRANSCRIBE_VERSION,
# and it replaces a tree fetched for an earlier release instead of letting the
# tests load a native the bindings were not generated against (the resolver
# would reject that one).
LIBFILE="${NATIVE_DIR}/libtranscribe.so"
if [[ "$OS" = "Darwin" ]]; then LIBFILE="${NATIVE_DIR}/libtranscribe.dylib"; fi
case "$OS" in
  MINGW*|MSYS*|CYGWIN*) LIBFILE="${NATIVE_DIR}/transcribe.dll" ;;
  *) ;;
esac

echo "Fetching native libraries (no-op when already current)..."
dotnet run --project tools/FetchNative
if [[ ! -f "$LIBFILE" ]]; then
    echo "Error: Fetch failed. Native library still missing in ${NATIVE_DIR}." >&2
    exit 1
fi

echo ""
echo "Running integration tests (RID: ${RID})..."
echo ""

# Run tests with the model path. Coverlet collects line coverage and enforces a
# 70% total-line threshold by default (measured ~76% across Generator + wrapper
# + Interop; the threshold applies to the mean, not per module — the generated
# Interop P/Invoke surface sits lower by design). Coverlet resolves the output
# path relative to the test project directory, so use an absolute path to land
# it in ./test-results at the repo root (the CI upload expects it there).
#
# The format and threshold are overridable for consumers that need a different
# report (e.g. SonarCloud uses OpenCover and no threshold):
#   COVERLET_COLLECT=1 (default) | 0 disables coverage entirely
#   COVERLET_FORMAT=cobertura (default) | opencover | ...
#   COVERLET_THRESHOLD=70 (default; empty disables the gate)
#
# The CI enables coverage only on Linux (COVERLET_COLLECT=1 there): the
# quality gate is Linux-only by design, and the VSTest MSBuild integration
# (-p:CollectCoverage) is prone to an intermittent "Unable to read beyond the
# end of the stream" race on Windows/macOS shutdown (coverlet issues #1981/#1983).
COVERLET_COLLECT="${COVERLET_COLLECT:-1}"
COVERLET_FORMAT="${COVERLET_FORMAT:-cobertura}"
COVERLET_THRESHOLD="${COVERLET_THRESHOLD:-70}"

COVERAGE_ARGS=()
if [[ "$COVERLET_COLLECT" == "1" ]]; then
  mkdir -p "$(pwd)/test-results"
  COVERAGE_ARGS=(-p:CollectCoverage=true \
    "-p:CoverletOutputFormat=$COVERLET_FORMAT" \
    "-p:CoverletOutput=$(pwd)/test-results/coverage.$COVERLET_FORMAT.xml")
  if [[ -n "$COVERLET_THRESHOLD" ]]; then
    COVERAGE_ARGS+=(-p:Threshold="$COVERLET_THRESHOLD" -p:ThresholdType=line -p:ThresholdStat=total)
  fi
fi
dotnet test --logger "console;verbosity=detailed" \
  "${COVERAGE_ARGS[@]}"

echo ""
echo "=== Integration tests completed ==="
