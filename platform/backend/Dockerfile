FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore src/Hosts/IoTPlatform.WebApi/IoTPlatform.WebApi.csproj --locked-mode --verbosity minimal \
    && dotnet restore src/Hosts/IoTPlatform.Migration/IoTPlatform.Migration.csproj --locked-mode --verbosity minimal \
    && dotnet restore src/Hosts/IoTPlatform.DeviceGateway/IoTPlatform.DeviceGateway.csproj --locked-mode --verbosity minimal \
    && dotnet restore tools/IoTPlatform.ModbusSimulator/IoTPlatform.ModbusSimulator.csproj --locked-mode --verbosity minimal \
    && dotnet publish src/Hosts/IoTPlatform.WebApi/IoTPlatform.WebApi.csproj \
      --configuration Release \
      --no-restore \
      --output /app/api \
    && dotnet publish src/Hosts/IoTPlatform.Migration/IoTPlatform.Migration.csproj \
      --configuration Release \
      --no-restore \
      --output /app/migration \
    && dotnet publish src/Hosts/IoTPlatform.DeviceGateway/IoTPlatform.DeviceGateway.csproj \
      --configuration Release \
      --no-restore \
      --output /app/gateway \
    && dotnet publish tools/IoTPlatform.ModbusSimulator/IoTPlatform.ModbusSimulator.csproj \
      --configuration Release \
      --no-restore \
      --output /app/modbus-simulator

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app/api
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production
COPY --from=build /app/api /app/api
COPY --from=build /app/migration /app/migration
COPY --from=build /app/gateway /app/gateway
COPY --from=build /app/modbus-simulator /app/modbus-simulator
USER root
RUN mkdir -p /app/keys /app/edge && chown app:app /app/keys /app/edge
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet"]
CMD ["IoTPlatform.WebApi.dll"]
