// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgStream.h"

namespace xg
{
    class JSON
    {
    public:
        JSON();
        ~JSON();
        JSON(const JSON&) = delete;
        JSON& operator=(const JSON&) = delete;

        bool Load(Stream& stream);
        bool Save(Stream& stream) const;

        // Accessors
        bool GetBool(const char* key, bool defaultValue = false) const;
        int GetInt(const char* key, int defaultValue = 0) const;
        float GetFloat(const char* key, float defaultValue = 0.0f) const;
        const char* GetString(const char* key, const char* defaultValue = "") const;
        void SetBool(const char* key, bool value);
        void SetInt(const char* key, int value);
        void SetFloat(const char* key, float value);
        void SetString(const char* key, const char* value);

        bool Has(const char* key) const;

        // Copies the object stored under key into out; false when key is missing or not an object.
        bool GetTable(const char* key, JSON& out) const;
        // Members of the object stored under key, in file order. GetObjectKey returns null and GetObjectItem false
        // when key is missing, not an object or index is out of range; GetObjectItem copies object values only and
        // GetObjectString returns string values only (null otherwise).
        int GetObjectSize(const char* key) const;
        const char* GetObjectKey(const char* key, int index) const;
        bool GetObjectItem(const char* key, int index, JSON& out) const;
        const char* GetObjectString(const char* key, int index) const;
        // This document's key that matches name ignoring case, or null.
        const char* FindKey(const char* name) const;
        // Number of elements of the array stored under key; 0 when key is missing or not an array.
        int GetArraySize(const char* key) const;
        // Copies the object at index of the array stored under key into out; false when it is not an object.
        bool GetArrayItem(const char* key, int index, JSON& out) const;
        // Numbers inside an array (defaultValue when the item is missing or not a number).
        float GetArrayFloat(const char* key, int index, float defaultValue = 0.0f) const;
        uint32_t GetArrayUInt(const char* key, int index, uint32_t defaultValue = 0) const;
        // A string inside an array, valid until the next call; defaultValue when the item is missing or not a string.
        const char* GetArrayString(const char* key, int index, const char* defaultValue = nullptr) const;
        const char* ToString() const;

    private:
        struct Impl;
        Impl* impl;
    };
}
