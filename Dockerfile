FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY PodcastStudio.csproj ./
RUN dotnet restore
COPY . ./
RUN dotnet publish -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS dotnet-runtime

# Bookworm's FFmpeg 5.1 passed the low-memory Pi test. Keep it in the same
# distribution as its libraries; copy the .NET runtime separately.
FROM debian:bookworm-slim
RUN apt-get update && apt-get install -y --no-install-recommends \
    ffmpeg ca-certificates libicu72 libssl3 libstdc++6 zlib1g libgcc-s1 \
    && rm -rf /var/lib/apt/lists/*
COPY --from=dotnet-runtime /usr/share/dotnet /usr/share/dotnet
ENV DOTNET_ROOT=/usr/share/dotnet PATH=/usr/share/dotnet:$PATH DOTNET_RUNNING_IN_CONTAINER=true
RUN dotnet --list-runtimes && ffmpeg -version | grep -E '^ffmpeg version 5[.]1'
WORKDIR /app
COPY --from=build /app/publish ./
ENV ASPNETCORE_HTTP_PORTS=8080 PODCAST_DATA=/data
EXPOSE 8080
ENTRYPOINT ["dotnet", "PodcastStudio.dll"]
