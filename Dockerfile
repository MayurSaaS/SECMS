FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY SECMS.sln ./
COPY src/SECMS.Domain/SECMS.Domain.csproj src/SECMS.Domain/
COPY src/SECMS.Infrastructure/SECMS.Infrastructure.csproj src/SECMS.Infrastructure/
COPY src/SECMS.Api/SECMS.Api.csproj src/SECMS.Api/
RUN dotnet restore src/SECMS.Api/SECMS.Api.csproj

COPY src/ src/
RUN dotnet publish src/SECMS.Api/SECMS.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN mkdir -p /app/data
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "SECMS.Api.dll"]
