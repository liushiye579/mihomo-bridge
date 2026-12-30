include $(TOPDIR)/rules.mk

PKG_NAME:=mihomo-bridge
PKG_VERSION:=0.1.1
PKG_RELEASE:=1

include $(INCLUDE_DIR)/package.mk

define Package/mihomo-bridge
  SECTION:=net
  CATEGORY:=Network
  TITLE:=Subscription bridge for Mihomo/OpenClash
  DEPENDS:=+ca-certificates +libopenssl3
  MAINTAINER:=local
endef

define Package/mihomo-bridge/description
  Standalone procd service that pulls the OpenClash subscription, applies
  UCI-driven YAML overrides, and hot-reloads Mihomo without restarting OpenClash.
endef

define Package/mihomo-bridge/install
	$(INSTALL_DIR) $(1)/usr/bin
	$(INSTALL_BIN) $(CURDIR)/files/mihomo-bridge $(1)/usr/bin/mihomo-bridge
	$(INSTALL_DIR) $(1)/etc/init.d
	$(INSTALL_BIN) $(CURDIR)/files/etc/init.d/mihomo_bridge $(1)/etc/init.d/mihomo_bridge
	$(INSTALL_DIR) $(1)/etc/config
	$(INSTALL_CONF) $(CURDIR)/files/etc/config/mihomo_bridge $(1)/etc/config/mihomo_bridge
	$(INSTALL_DIR) $(1)/usr/share/mihomo-bridge
	$(INSTALL_DATA) $(CURDIR)/files/usr/share/mihomo-bridge/version $(1)/usr/share/mihomo-bridge/version
endef

$(eval $(call BuildPackage,mihomo-bridge))
