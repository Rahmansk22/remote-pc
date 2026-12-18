FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY RemotePc.Relay/RemotePc.Relay.csproj RemotePc.Relay/
RUN dotnet restore RemotePc.Relay/RemotePc.Relay.csproj
COPY RemotePc.Relay/ RemotePc.Relay/
RUN dotnet publish RemotePc.Relay/RemotePc.Relay.csproj -c Release -o /app/publish

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["sh", "-c", "ASPNETCORE_URLS=http://+:${PORT:-8080} exec dotnet RemotePc.Relay.dll"]
