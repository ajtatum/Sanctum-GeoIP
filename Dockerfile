FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY Sanctum.csproj .
RUN dotnet restore -p:Configuration=Release
COPY *.cs .
RUN dotnet publish -c Release --no-restore -o /out /p:UseAppHost=false && dotnet /out/Sanctum.dll --self-test
FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /out/ ./
ENV ASPNETCORE_URLS=http://+:8787 DOTNET_EnableDiagnostics=0
EXPOSE 8787
USER $APP_UID
ENTRYPOINT ["dotnet","Sanctum.dll"]
