FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["ScalingAndDeployment/ScalingAndDeployment.csproj", "ScalingAndDeployment/"]
COPY ["ChatDomain/ChatDomain.csproj", "ChatDomain/"]
RUN dotnet restore "ScalingAndDeployment/ScalingAndDeployment.csproj"
COPY . .
WORKDIR "/src/ScalingAndDeployment"
RUN dotnet publish "ScalingAndDeployment.csproj" -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "ScalingAndDeployment.dll"]
