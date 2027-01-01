# syntax=docker/dockerfile:1

# Linux x64 image for TranscribeCppSharp.Server (CPU + Vulkan native runtime).
# Build from the repository root:
#   docker build -t transcribecppsharp-server .
# Run with the model, a server API key and the cache volume on the command line:
#   docker run --rm -p 8080:8080 -v transcribe-models:/data/cache \
#     -e TRANSCRIBE_SERVER_API_KEY=change-me \
#     transcribecppsharp-server --model whisper-tiny --allow-download
#
# Alpine is not an option for the runtime: upstream transcribe.cpp ships glibc
# binaries only, so a musl image would need its own native build. The runtime
# is therefore the small glibc-based Ubuntu chiseled runtime-deps image; the
# server itself is published with NativeAOT so no .NET/ASP.NET shared runtime
# is shipped in the final image.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# NativeAOT needs a native linker. Keep the toolchain in the build stage only.
RUN apt-get -o Acquire::Retries=5 update \
 && apt-get install -y --no-install-recommends clang zlib1g-dev \
 && rm -rf /var/lib/apt/lists/*

COPY . .
# Fetch the pinned transcribe.cpp release for linux-x64 (sha256 verified) and
# publish the RID-specific server so the native libraries land next to the DLL.
RUN dotnet run --project tools/FetchNative \
 && dotnet publish src/TranscribeCppSharp.Server/TranscribeCppSharp.Server.csproj \
      -c Release -r linux-x64 -p:PublishAot=true -p:StripSymbols=true \
      -p:TranscribeTargetFrameworks=net10.0 \
      -p:RuntimeIdentifiers=linux-x64 -p:ToolPackageRuntimeIdentifiers=linux-x64 \
      -o /app/publish

# The server only shells out to ffmpeg to decode non-WAV uploads. Ubuntu's
# ffmpeg package drags in ~415 MB of libraries (LLVM/Mesa, video encoders,
# speech syntheses, ...). Build a tiny ffmpeg instead: only the demuxers,
# decoders and parsers needed for common audio formats, no external libraries,
# no x86 asm and no video stack. The resulting binary is a few MB and links
# only the glibc already present in the runtime image.
FROM ubuntu:26.04 AS ffmpeg-build
ARG FFMPEG_VERSION=6.1.1
ARG FFMPEG_SHA256=8684f4b00f94b85461884c3719382f1261f0d9eb3d59640a1f4ac0873616f968

RUN apt-get -o Acquire::Retries=5 update \
 && apt-get install -y --no-install-recommends \
      build-essential ca-certificates curl xz-utils libvulkan1 \
 && rm -rf /var/lib/apt/lists/* \
 && curl -fsSL "https://ffmpeg.org/releases/ffmpeg-${FFMPEG_VERSION}.tar.xz" -o /tmp/ffmpeg.tar.xz \
 && echo "${FFMPEG_SHA256}  /tmp/ffmpeg.tar.xz" | sha256sum -c - \
 && mkdir -p /tmp/ffmpeg-src /out/usr/local/bin /out/usr/lib/x86_64-linux-gnu /out/data/cache \
 && tar -xJf /tmp/ffmpeg.tar.xz -C /tmp/ffmpeg-src --strip-components=1 \
 && cd /tmp/ffmpeg-src \
 && ./configure \
      --prefix=/usr/local \
      --disable-doc --disable-debug --disable-network --disable-autodetect \
      --disable-everything --disable-x86asm \
      --enable-ffmpeg --disable-ffplay --disable-ffprobe \
      --enable-protocol=file,pipe \
      --enable-demuxer=aac,ac3,aiff,amr,asf,eac3,flac,matroska,mov,mp3,ogg,w64,wav \
      --enable-decoder=aac,aac_fixed,aac_latm,ac3,alac,amrnb,amrwb,dca,eac3,flac,mp1,mp2,mp2float,mp3,mp3float,mp3on4,mp3on4float,opus,pcm_alaw,pcm_f32be,pcm_f32le,pcm_f64be,pcm_f64le,pcm_mulaw,pcm_s16be,pcm_s16le,pcm_s24be,pcm_s24le,pcm_s32be,pcm_s32le,pcm_u8,vorbis,wmapro,wmav1,wmav2 \
      --enable-parser=aac,aac_latm,ac3,dca,flac,mpegaudio,opus,vorbis \
      --enable-filter=aresample,aformat,anull,format \
      --enable-muxer=pcm_f32le --enable-encoder=pcm_f32le \
      --enable-swresample \
 && make -j"$(nproc)" ffmpeg \
 && install -s -m 755 ffmpeg /out/usr/local/bin/ffmpeg \
 && cp -L /usr/lib/x86_64-linux-gnu/libvulkan.so.1 /out/usr/lib/x86_64-linux-gnu/libvulkan.so.1 \
 && chown -R 1654:1654 /out/data/cache

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled AS runtime

LABEL org.opencontainers.image.source="https://github.com/manuc66/TranscribeCppSharp" \
      org.opencontainers.image.title="TranscribeCppSharp.Server" \
      org.opencontainers.image.licenses="MIT"

WORKDIR /app
COPY --from=build /app/publish/TranscribeCppSharp.Server /app/TranscribeCppSharp.Server
COPY --from=build /app/publish/contract.json /app/contract.json
COPY --from=build /app/publish/*.so /app/
COPY --from=ffmpeg-build /out/usr/local/bin/ffmpeg /usr/local/bin/ffmpeg
COPY --from=ffmpeg-build /out/usr/lib/x86_64-linux-gnu/libvulkan.so.1 /usr/lib/x86_64-linux-gnu/libvulkan.so.1

# Keep downloaded models on a volume so restarting the container does not
# download them again.
ENV XDG_CACHE_HOME=/data/cache
COPY --from=ffmpeg-build --chown=1654:1654 /out/data/cache /data/cache
VOLUME ["/data/cache"]

EXPOSE 8080
USER $APP_UID

# The server binds loopback by default; inside the container it must listen on
# all interfaces for `-p 8080:8080` to reach it. The non-loopback bind requires
# an API key (TRANSCRIBE_SERVER_API_KEY/--api-key) or explicit --insecure-bind.
# A later --urls in the command line overrides this default.
ENTRYPOINT ["/app/TranscribeCppSharp.Server", "--urls", "http://0.0.0.0:8080"]
