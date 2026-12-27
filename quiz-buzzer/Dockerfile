# Builds any of the services. PROJECT is its folder, such as src/QuizBuzzer.Game.

# Not Alpine, because the gRPC compiler does not run on it.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble AS build
WORKDIR /source
COPY . .
# Before PROJECT is set, so that all the images share this step. The cache keeps downloaded packages between builds.
# It is locked because two restores at once could damage it.
RUN --mount=type=cache,target=/root/.nuget/packages,sharing=locked dotnet restore
ARG PROJECT
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet publish $PROJECT --no-restore --configuration Release --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-alpine3.24
ARG PROJECT
WORKDIR /app
COPY --from=build /app .
# The base image listens on an unencrypted port unless this is cleared. Services without a web server ignore both.
ENV ASPNETCORE_HTTP_PORTS= ASPNETCORE_HTTPS_PORTS=5001
ENV PROJECT=$PROJECT
USER $APP_UID
# Runs, for example, QuizBuzzer.Game.dll. With exec, the service receives the signal to stop.
ENTRYPOINT ["sh", "-c", "exec dotnet \"$(basename $PROJECT).dll\" \"$@\"", "service"]
