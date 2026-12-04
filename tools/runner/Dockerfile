FROM mcr.microsoft.com/dotnet/runtime-deps:11.0 AS tools
ARG TARGETARCH
RUN test "$TARGETARCH" = amd64 \
    && apt-get update \
    && apt-get install -y --no-install-recommends curl gcc git libc6-dev make tar gzip \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /src
RUN mkdir -p /out/bin /out/licenses \
    && curl -fsSLo fastchess.tar https://github.com/Disservin/fastchess/releases/download/v1.8.3-alpha/fastchess-linux-x86-64.tar \
    && echo '7ab4879eda78de88f210d87c04c65f9ea274d20e18d4f1745c6a3ddd8ef35d7e  fastchess.tar' | sha256sum -c - \
    && tar -xf fastchess.tar \
    && install -m 0755 fastchess-linux-x86-64/fastchess /out/bin/fastchess \
    && install -m 0644 fastchess-linux-x86-64/LICENSE /out/licenses/fastchess.LICENSE \
    && tar -czf /out/licenses/fastchess-source.tar.gz --exclude=fastchess-linux-x86-64/fastchess fastchess-linux-x86-64
RUN git clone --quiet --depth=1 --branch v1.2.6 https://github.com/michiguel/Ordo ordo \
    && test "$(git -C ordo rev-parse HEAD)" = 17eec774f2e4b9fdd2b1b38739f55ea221fb851a \
    && make -C ordo CC='gcc -std=gnu17 -march=x86-64' \
    && install -m 0755 ordo/ordo /out/bin/ordo \
    && install -m 0644 ordo/LICENSE.txt /out/licenses/ordo.LICENSE \
    && git -C ordo archive --format=tar.gz HEAD > /out/licenses/ordo-source.tar.gz

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS worker
WORKDIR /src
COPY global.json .
COPY src/Veloce.Runner/ src/Veloce.Runner/
RUN dotnet publish src/Veloce.Runner/Veloce.Runner.csproj -c Release -r linux-x64 --self-contained true -o /out/worker

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS engines
RUN apt-get update \
    && apt-get install -y --no-install-recommends cmake gcc g++ git golang-go jq make \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY tools/runner/build-engines.sh tools/runner/engines.json tools/runner/
RUN tools/runner/build-engines.sh tools/runner/engines.json /out/engines \
    && jq -er '.engines[].id' tools/runner/engines.json > /out/engine-ids

FROM mcr.microsoft.com/dotnet/runtime-deps:11.0 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends bash tar gzip ca-certificates libstdc++6 libgcc-s1 \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /work
COPY --from=tools /out/bin/ /usr/local/bin/
COPY --from=tools /out/licenses/ /opt/veloce/licenses/
COPY --from=worker /out/worker/ /opt/veloce/worker/
COPY --from=engines /out/engines/ /opt/veloce/engines/
COPY data/openings/8moves_v3.pgn tools/runner/engines.json /opt/veloce/
COPY --chmod=0755 tools/runner/remote-job.sh /opt/veloce/remote-job.sh
RUN --mount=from=engines,source=/out/engine-ids,target=/tmp/engine-ids \
    set -e; \
    fastchess --version; \
    ordo --version; \
    /opt/veloce/worker/Veloce.Runner --help; \
    while IFS= read -r id; do test -x "/opt/veloce/engines/$id/$id"; done < /tmp/engine-ids

CMD ["/bin/sleep", "3600"]
