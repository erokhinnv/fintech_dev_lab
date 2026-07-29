FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/CandidateService/CandidateService.csproj src/CandidateService/
RUN dotnet restore src/CandidateService/CandidateService.csproj

COPY src/CandidateService/ src/CandidateService/
RUN dotnet publish src/CandidateService/CandidateService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
ENV SQLITE_PATH=/data/candidate.db

RUN mkdir -p /data
COPY --from=build /app/publish .

EXPOSE 8080
ENTRYPOINT ["dotnet", "CandidateService.dll"]
