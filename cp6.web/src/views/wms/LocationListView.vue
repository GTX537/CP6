<template>
  <WarehouseMasterOwnerView kind="locations">
    <template #warehouse-tools="{ warehouseId }">
      <SpaceTargetCatalogue :key="warehouseId" :warehouse-id="warehouseId" />
    </template>
  </WarehouseMasterOwnerView>
</template>
<script setup lang="ts">
import SpaceTargetCatalogue from './SpaceTargetCatalogue.vue'
import WarehouseMasterOwnerView from './WarehouseMasterOwnerView.vue'
</script>
