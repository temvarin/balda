# Optional multi-stage container image for portability to an existing Container Apps Environment.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props Balda.slnx ./
COPY src/Balda.Domain/Balda.Domain.csproj src/Balda.Domain/
COPY src/Balda.Application/Balda.Application.csproj src/Balda.Application/
COPY src/Balda.Contracts/Balda.Contracts.csproj src/Balda.Contracts/
COPY src/Balda.Infrastructure/Balda.Infrastructure.csproj src/Balda.Infrastructure/
COPY src/Balda.Client/Balda.Client.csproj src/Balda.Client/
COPY src/Balda.Server/Balda.Server.csproj src/Balda.Server/

RUN dotnet restore src/Balda.Server/Balda.Server.csproj

COPY src/ src/
RUN dotnet publish src/Balda.Server/Balda.Server.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0-chiseled AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Balda.Server.dll"]
