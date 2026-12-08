FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY api/ForeverPool.csproj api/
COPY shared/ReportCategories.cs shared/
RUN dotnet restore api/ForeverPool.csproj
COPY api/ api/
RUN dotnet publish api/ForeverPool.csproj -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_HTTP_PORTS=10000
EXPOSE 10000
USER app
ENTRYPOINT ["dotnet", "ForeverPool.dll"]
