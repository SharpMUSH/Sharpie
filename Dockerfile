# Sharpie: the SharpMUSH Discord help bot.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Sharpie.Core/Sharpie.Core.csproj src/Sharpie.Core/
COPY src/Sharpie/Sharpie.csproj src/Sharpie/
RUN dotnet restore src/Sharpie/Sharpie.csproj
COPY src/ src/
RUN dotnet publish src/Sharpie/Sharpie.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:11.0
# git keeps shallow checkouts of the public docs repositories the index is built from.
RUN apt-get update \
	&& apt-get install -y --no-install-recommends git ca-certificates \
	&& rm -rf /var/lib/apt/lists/* \
	&& mkdir /data && chown $APP_UID /data
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENV Sharpie__DataPath=/data
VOLUME /data
ENTRYPOINT ["dotnet", "Sharpie.dll"]
