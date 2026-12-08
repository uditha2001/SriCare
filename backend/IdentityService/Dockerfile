FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
ENV NUGET_ENHANCED_MAX_NETWORK_TRY_COUNT=10 \
	NUGET_ENHANCED_NETWORK_RETRY_DELAY_MILLISECONDS=2000 \
	NUGET_HTTP_TIMEOUT_SECONDS=300
COPY backend/ .
RUN dotnet restore IdentityService/IdentityService.csproj --disable-parallel
RUN dotnet publish IdentityService/IdentityService.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
RUN mkdir /app/keys && chown $APP_UID /app/keys
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "SriCare.IdentityService.dll"]
