# Build the headless publish output in GitHub Actions first, then:
# docker build --build-arg QQBOT_ARTIFACT_DIR=artifacts/stage/qqbot-headless-linux-x64 -t qqbot:local .
# This Dockerfile does not compile .NET or native code.
ARG QQBOT_ARTIFACT_DIR=artifacts/headless/linux-x64
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled
WORKDIR /opt/qqbot
ARG QQBOT_ARTIFACT_DIR
COPY --chown=1654:1654 ${QQBOT_ARTIFACT_DIR}/ ./
COPY --chown=1654:1654 --chmod=700 deploy/docker-data/ /data/
USER 1654
VOLUME ["/data"]
ENV QQBOT_DATA_DIR=/data \
    DOTNET_RUNNING_IN_CONTAINER=true
ENTRYPOINT ["/opt/qqbot/qqbot"]
CMD ["run", "--data-dir", "/data"]
