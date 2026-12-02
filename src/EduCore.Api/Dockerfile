FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/EduCore.Domain/ src/EduCore.Domain/
COPY src/EduCore.Infrastructure/ src/EduCore.Infrastructure/
COPY src/EduCore.Api/ src/EduCore.Api/
RUN dotnet publish src/EduCore.Api/EduCore.Api.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "EduCore.Api.dll"]
