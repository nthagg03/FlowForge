# Stage 1: Restore and publish
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY FlowForge/FlowForge.csproj ./FlowForge/
RUN dotnet restore FlowForge/FlowForge.csproj

COPY FlowForge/ ./FlowForge/
RUN dotnet publish FlowForge/FlowForge.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# Stage 2: Minimal runtime image
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

COPY --from=build /app/publish ./

USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "FlowForge.dll"]
