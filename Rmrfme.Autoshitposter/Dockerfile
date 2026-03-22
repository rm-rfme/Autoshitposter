# ── Build stage ───────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY ["Rmrfme.Autoshitposter/Rmrfme.Autoshitposter.csproj", "Rmrfme.Autoshitposter/"]
RUN dotnet restore "Rmrfme.Autoshitposter/Rmrfme.Autoshitposter.csproj"

COPY . .
WORKDIR "/src/Rmrfme.Autoshitposter"
RUN dotnet publish "Rmrfme.Autoshitposter.csproj" \
    -c Release \
    -o /app/publish \
    /p:UseAppHost=false

# ── Runtime stage ─────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "Autoshitposter.dll"]
