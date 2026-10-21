FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /app
COPY CopilotStudioA2A.csproj packages.lock.json ./
RUN dotnet restore CopilotStudioA2A.csproj --locked-mode
COPY Program.cs ./
COPY Services/ ./Services/
COPY appsettings.json ./
RUN dotnet publish CopilotStudioA2A.csproj -c Release --no-restore \
    -warnaserror -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS runtime
WORKDIR /app
LABEL com.azure.containerizationassist.createdby="containerization-assist"
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /var/lib/copilot-studio-a2a/state \
    && chown "$APP_UID:$APP_UID" /var/lib/copilot-studio-a2a/state \
    && chmod 0700 /var/lib/copilot-studio-a2a/state
COPY --from=build /out/ ./
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    State__Directory=/var/lib/copilot-studio-a2a/state
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=5s --start-period=30s --retries=3 \
    CMD curl --fail --silent --show-error --max-time 4 http://localhost:8080/health/ready || exit 1
USER $APP_UID
ENTRYPOINT ["dotnet", "CopilotStudioA2A.dll"]
