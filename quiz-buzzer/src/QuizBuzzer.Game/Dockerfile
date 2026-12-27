# Not Alpine, because the gRPC compiler does not run on it.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble AS build
WORKDIR /source

# Restore first, so that packages are downloaded again only when these files change.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/QuizBuzzer.Certificates/*.csproj src/QuizBuzzer.Certificates/
COPY src/QuizBuzzer.Contracts/*.csproj src/QuizBuzzer.Contracts/
COPY src/QuizBuzzer.Game/*.csproj src/QuizBuzzer.Game/
RUN dotnet restore src/QuizBuzzer.Game

COPY src/ src/
RUN dotnet publish src/QuizBuzzer.Game --no-restore --configuration Release --output /app -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-alpine3.24
WORKDIR /app
COPY --from=build /app .
# The base image listens on an unencrypted port unless this is cleared.
ENV ASPNETCORE_HTTP_PORTS= ASPNETCORE_HTTPS_PORTS=5001
USER $APP_UID
ENTRYPOINT ["dotnet", "QuizBuzzer.Game.dll"]
