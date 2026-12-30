include $(TOPDIR)/rules.mk

PKG_NAME:=luci-app-mihomo-bridge
PKG_VERSION:=0.1.1
PKG_RELEASE:=1

include $(INCLUDE_DIR)/package.mk

define Package/luci-app-mihomo-bridge
  SECTION:=luci
  CATEGORY:=LuCI
  SUBMENU:=3. Applications
  TITLE:=LuCI interface for MihomoBridge
  DEPENDS:=+luci-base +rpcd
  PKGARCH:=all
endef

define Package/luci-app-mihomo-bridge/description
  Independent LuCI management page for MihomoBridge UCI rules, DNS mode,
  status and manual update trigger. Does not depend on luci-app-openclash.
endef

define Package/luci-app-mihomo-bridge/install
	$(INSTALL_DIR) $(1)/usr/share/luci/menu.d
	$(INSTALL_DATA) $(CURDIR)/files/usr/share/luci/menu.d/luci-app-mihomo-bridge.json $(1)/usr/share/luci/menu.d/
	$(INSTALL_DIR) $(1)/usr/share/rpcd/acl.d
	$(INSTALL_DATA) $(CURDIR)/files/usr/share/rpcd/acl.d/luci-app-mihomo-bridge.json $(1)/usr/share/rpcd/acl.d/
	$(INSTALL_DIR) $(1)/www/luci-static/resources/view/mihomo-bridge
	$(INSTALL_DATA) $(CURDIR)/files/www/luci-static/resources/view/mihomo-bridge/*.js $(1)/www/luci-static/resources/view/mihomo-bridge/
endef

$(eval $(call BuildPackage,luci-app-mihomo-bridge))
