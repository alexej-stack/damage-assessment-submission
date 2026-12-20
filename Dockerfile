FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json ./
COPY src/Intake.Api/Intake.Api.csproj src/Intake.Api/
RUN dotnet restore src/Intake.Api/Intake.Api.csproj
COPY src/Intake.Api/ src/Intake.Api/
RUN dotnet publish src/Intake.Api/Intake.Api.csproj -c Release --no-restore -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /publish/ ./
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Intake.Api.dll"]
